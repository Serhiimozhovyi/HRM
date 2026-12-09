using System.Reflection;
using System.Text.Json;
using Hrm.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Hrm.Platform.Messaging;

/// <summary>
/// Диспетчер outbox контексту: таблиці outbox_message / inbox_message беруться з моделі <typeparamref name="TContext"/>
/// (спільна <c>platform</c> або власна схема модуля), імена подій — з реєстру контексту
/// (<see cref="IOutboxEventRegistry{TContext}"/>): події модуля з власним outbox не потрапляють у глобальний реєстр.
/// </summary>
public class OutboxDispatcher<TContext>(
    IServiceProvider services, TContext db, TimeProvider time, IOutboxEventRegistry<TContext> registry, ILogger logger)
    where TContext : HrmDbContext
{
    public const int BatchSize = 100;
    public const int MaxAttempts = 10;
    public const string InboxPrimaryKey = "pk_inbox_message";
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Забирає пачку в оренду (коротка транзакція), доставляє кожне повідомлення окремо й позначає результат
    /// окремою короткою транзакцією. Повертає кількість забраних повідомлень.
    /// </summary>
    public async Task<int> DispatchBatch(CancellationToken ct)
    {
        var claimed = await Claim(ct);
        foreach (var id in claimed)
        {
            string? error = null;
            try { await Deliver(id, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                error = ex.Message.Length > 2000 ? ex.Message[..2000] : ex.Message;
                logger.LogWarning(ex, "Повідомлення outbox {MessageId} не доставлено", id.Id);
            }
            await Complete(id.Id, error, ct);
        }
        return claimed.Count;
    }

    private sealed record Claimed(Guid Id, string Type, string Payload);

    private string OutboxTable()
    {
        var entity = db.Model.FindEntityType(typeof(OutboxMessage))!;
        return $"\"{entity.GetSchema()}\".\"{entity.GetTableName()}\"";
    }

    private async Task<List<Claimed>> Claim(CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = time.GetUtcNow();
        // Ім'я таблиці — з моделі EF (константа модуля), не користувацький ввід; значення — параметри.
#pragma warning disable EF1002
        var batch = await db.OutboxMessages
            .FromSqlRaw($$"""
                select * from {{OutboxTable()}}
                where status in ('pending', 'processing') and next_attempt_at <= {0}
                order by created_at, id
                limit {{BatchSize}}
                for update skip locked
                """, now)
            .ToListAsync(ct);
#pragma warning restore EF1002
        foreach (var message in batch)
        {
            message.Status = OutboxStatus.Processing;
            message.NextAttemptAt = now + Lease;
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return batch.Select(m => new Claimed(m.Id, m.Type, m.Payload)).ToList();
    }

    private async Task Complete(Guid id, string? error, CancellationToken ct)
    {
        var message = await db.OutboxMessages.FirstOrDefaultAsync(m => m.Id == id, ct);
        if (message is null) return;
        if (error is null)
        {
            message.Status = OutboxStatus.Processed;
            message.ProcessedAt = time.GetUtcNow();
            message.LastError = null;
        }
        else
        {
            message.Attempts++;
            message.LastError = error;
            if (message.Attempts >= MaxAttempts)
            {
                message.Status = OutboxStatus.Dead;
                logger.LogError("Повідомлення outbox {MessageId} ({Type}) стало dead", id, message.Type);
            }
            else
            {
                message.Status = OutboxStatus.Pending;
                message.NextAttemptAt = time.GetUtcNow().AddSeconds(Math.Pow(2, message.Attempts) * 10);
            }
        }
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
    }

    private async Task Deliver(Claimed message, CancellationToken ct)
    {
        var eventType = registry.Resolve(message.Type)
            ?? throw new InvalidOperationException($"Невідома подія {message.Type}.");
        var evt = JsonSerializer.Deserialize(message.Payload, eventType)!;
        var handlerType = typeof(IIntegrationEventHandler<>).MakeGenericType(eventType);

        List<Type> handlers;
        using (var probe = services.CreateScope())
            handlers = probe.ServiceProvider.GetServices(handlerType).Select(h => h!.GetType()).ToList();

        foreach (var implementation in handlers)
        {
            var name = implementation.FullName!;
            if (await db.InboxMessages.AsNoTracking().AnyAsync(i => i.MessageId == message.Id && i.Handler == name, ct))
                continue;

            // Окрема область на обробник: збій одного не залишає стану в контексті іншого.
            using var scope = services.CreateScope();
            var idempotency = scope.ServiceProvider.GetRequiredService<IdempotencyScope>();
            idempotency.Begin(new InboxKey(message.Id, name), OwnContexts(implementation));
            var handler = scope.ServiceProvider.GetServices(handlerType).First(h => h!.GetType() == implementation)!;
            try
            {
                var task = (Task)handlerType.GetMethod("Handle")!.Invoke(handler, [evt, ct])!;
                await task;
            }
            catch (Exception ex) when (IsInboxDuplicate(ex))
            {
                continue;
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                throw ex.InnerException;
            }

            // Обробник не торкався БД: фіксуємо inbox окремо (захист від повтору після збою наступного обробника).
            if (!idempotency.Consumed) await MarkInbox(message.Id, name, ct);
        }
    }

    /// <summary>DbContext-и, які обробник отримує в конструкторі: лише їхній SaveChanges забирає inbox.</summary>
    private static IReadOnlySet<Type> OwnContexts(Type handler) =>
        handler.GetConstructors()
            .SelectMany(c => c.GetParameters())
            .Select(p => p.ParameterType)
            .Where(t => typeof(DbContext).IsAssignableFrom(t))
            .ToHashSet();

    private async Task MarkInbox(Guid messageId, string handler, CancellationToken ct)
    {
        db.InboxMessages.Add(new InboxMessage { MessageId = messageId, Handler = handler, ProcessedAt = time.GetUtcNow() });
        try { await db.SaveChangesAsync(ct); }
        catch (Exception ex) when (IsInboxDuplicate(ex)) { }
        finally { db.ChangeTracker.Clear(); }
    }

    public static bool IsInboxDuplicate(Exception ex) =>
        ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: InboxPrimaryKey }
        || ex is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: InboxPrimaryKey };
}

/// <summary>Диспетчер спільного outbox (<c>platform.outbox_message</c>); події — з глобального реєстру Contracts.</summary>
public sealed class OutboxDispatcher(
    IServiceProvider services, PlatformDbContext db, TimeProvider time,
    IOutboxEventRegistry<PlatformDbContext> registry, ILogger<OutboxDispatcher> logger)
    : OutboxDispatcher<PlatformDbContext>(services, db, time, registry, logger);
