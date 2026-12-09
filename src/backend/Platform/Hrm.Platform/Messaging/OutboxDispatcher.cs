using System.Text.Json;
using Hrm.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hrm.Platform.Messaging;

public sealed class OutboxDispatcher(
    IServiceProvider services, PlatformDbContext db, TimeProvider time, ILogger<OutboxDispatcher> logger)
{
    public const int BatchSize = 100;
    public const int MaxAttempts = 10;

    /// <summary>Забирає пачку (FOR UPDATE SKIP LOCKED) і доставляє підписникам. Повертає кількість оброблених.</summary>
    public async Task<int> DispatchBatch(CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = time.GetUtcNow();
        var batch = await db.OutboxMessages
            .FromSql($"""
                select * from platform.outbox_message
                where status = 'pending' and next_attempt_at <= {now}
                order by created_at, id
                limit {BatchSize}
                for update skip locked
                """)
            .ToListAsync(ct);

        foreach (var message in batch)
        {
            try
            {
                await Deliver(message, ct);
                message.Status = OutboxStatus.Processed;
                message.ProcessedAt = time.GetUtcNow();
                message.LastError = null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                message.Attempts++;
                message.LastError = ex.Message.Length > 2000 ? ex.Message[..2000] : ex.Message;
                if (message.Attempts >= MaxAttempts)
                {
                    message.Status = OutboxStatus.Dead;
                    logger.LogError(ex, "Повідомлення outbox {MessageId} ({Type}) стало dead", message.Id, message.Type);
                }
                else
                {
                    message.NextAttemptAt = time.GetUtcNow().AddSeconds(Math.Pow(2, message.Attempts) * 10);
                    logger.LogWarning(ex, "Повідомлення outbox {MessageId} не доставлено, спроба {Attempt}",
                        message.Id, message.Attempts);
                }
            }
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return batch.Count;
    }

    private async Task Deliver(OutboxMessage message, CancellationToken ct)
    {
        var eventType = Type.GetType(message.Type)
            ?? throw new InvalidOperationException($"Невідомий тип події {message.Type}.");
        var evt = JsonSerializer.Deserialize(message.Payload, eventType)!;
        var handlerType = typeof(IIntegrationEventHandler<>).MakeGenericType(eventType);

        using var scope = services.CreateScope();
        foreach (var handler in scope.ServiceProvider.GetServices(handlerType))
        {
            var name = handler!.GetType().FullName!;
            var done = await db.InboxMessages.AnyAsync(i => i.MessageId == message.Id && i.Handler == name, ct);
            if (done) continue;

            await (Task)handlerType.GetMethod("Handle")!.Invoke(handler, [evt, ct])!;
            db.InboxMessages.Add(new InboxMessage { MessageId = message.Id, Handler = name, ProcessedAt = time.GetUtcNow() });
            await db.SaveChangesAsync(ct);
        }
    }
}
