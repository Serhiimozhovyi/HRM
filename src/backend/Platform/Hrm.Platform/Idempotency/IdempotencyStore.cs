using Hrm.Platform.Features;
using Hrm.Platform.Persistence;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Platform.Idempotency;

public enum ReservationOutcome
{
    /// <summary>Бронь наша: виконуємо обробник.</summary>
    Acquired,

    /// <summary>Такий ключ і запит уже завершено: віддаємо збережену відповідь.</summary>
    Replay,

    /// <summary>Паралельний запит із цим ключем ще виконується.</summary>
    InProgress,

    /// <summary>Ключ уже використано для іншого запиту (інша операція чи відбиток).</summary>
    Reused
}

public sealed record StoredResponse(int Status, string? Location, string Body);

public sealed record Reservation(ReservationOutcome Outcome, Guid Id, StoredResponse? Stored);

/// <summary>
/// Сховище ключів ідемпотентності (ADR-0019). Кожна дія — окрема коротка транзакція власного <c>PlatformDbContext</c> (область
/// DI своя): бронь комітиться до виклику обробника й не залежить від його контексту. Атомарність дає унікальний індекс
/// <c>(actor, key)</c>, а не блокування в застосунку.
/// </summary>
public interface IIdempotencyStore
{
    Task<Reservation> Reserve(string actor, string key, string operation, string requestHash, CancellationToken ct);
    Task Complete(Guid id, int status, string? location, string body, CancellationToken ct);
    Task Release(Guid id, CancellationToken ct);

    /// <summary>
    /// Завершена (не прострочена) відповідь на (виконавець, ключ) для операції <paramref name="operation"/>, без бронювання — для фільтрів, які мають записати
    /// журнал доступу лише перед справжнім повтором. Відбиток запиту не перевіряє: остаточне рішення (повтор чи 422) ухвалює фільтр ідемпотентності.
    /// </summary>
    Task<StoredResponse?> FindCompleted(string actor, string key, string operation, CancellationToken ct);
}

public sealed class IdempotencyStore(IServiceScopeFactory scopes, IFieldProtector protector, TimeProvider time) : IIdempotencyStore
{
    /// <summary>Скільки бронь діє, поки обробник виконується (після цього її може забрати повтор: процес міг впасти).</summary>
    public static readonly TimeSpan LockDuration = TimeSpan.FromSeconds(60);

    public const string ResponseContextPrefix = "platform.idempotency_key:";

    public static string ResponseContext(Guid id) => $"{ResponseContextPrefix}{id}:response";

    public async Task<Reservation> Reserve(string actor, string key, string operation, string requestHash, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        var ttl = await scope.ServiceProvider.GetRequiredService<ISettings>()
            .Get(IdempotencySettings.TtlHours, IdempotencySettings.DefaultTtlHours, ct);

        for (var attempt = 0; attempt < 4; attempt++)
        {
            var now = time.GetUtcNow();
            var id = Guid.CreateVersion7();
            var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
                insert into platform.idempotency_key (id, actor, key, operation, request_hash, status, locked_until, created_at, expires_at)
                values ({id}, {actor}, {key}, {operation}, {requestHash}, {IdempotencyStatus.InProgress}, {now + LockDuration}, {now}, {now.AddHours(ttl)})
                on conflict (actor, key) do nothing
                """, ct);
            if (inserted == 1) return new Reservation(ReservationOutcome.Acquired, id, null);

            var existing = await db.Set<IdempotencyKey>().AsNoTracking().FirstOrDefaultAsync(k => k.Actor == actor && k.Key == key, ct);
            if (existing is null) continue; // рядок прибрали між вставкою й читанням: пробуємо ще раз

            if (existing.ExpiresAt <= now)
            {
                // Прострочений рядок, який джоба очищення ще не прибрала, не повинен ні повторювати відповідь, ні блокувати ключ.
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"delete from platform.idempotency_key where id = {existing.Id} and expires_at <= {now}", ct);
                continue;
            }
            if (existing.Operation != operation || existing.RequestHash != requestHash)
                return new Reservation(ReservationOutcome.Reused, existing.Id, null);
            if (existing.Status == IdempotencyStatus.Completed)
            {
                var body = protector.Unprotect(existing.ResponseProtected ?? "", ResponseContext(existing.Id));
                return new Reservation(ReservationOutcome.Replay, existing.Id,
                    new StoredResponse(existing.ResponseStatus ?? StatusCodes.Status200OK, existing.Location, body));
            }
            if (existing.LockedUntil is { } until && until > now)
                return new Reservation(ReservationOutcome.InProgress, existing.Id, null);

            // Бронь із минулим locked_until (процес упав): забирає лише один повтор, бо умова UPDATE містить стару мітку.
            var newLock = now + LockDuration;
            var taken = existing.LockedUntil is { } oldLock
                ? await db.Database.ExecuteSqlInterpolatedAsync($"""
                    update platform.idempotency_key set locked_until = {newLock}
                    where id = {existing.Id} and status = {IdempotencyStatus.InProgress} and locked_until = {oldLock}
                    """, ct)
                : await db.Database.ExecuteSqlInterpolatedAsync($"""
                    update platform.idempotency_key set locked_until = {newLock}
                    where id = {existing.Id} and status = {IdempotencyStatus.InProgress} and locked_until is null
                    """, ct);
            return new Reservation(taken == 1 ? ReservationOutcome.Acquired : ReservationOutcome.InProgress, existing.Id, null);
        }
        return new Reservation(ReservationOutcome.InProgress, Guid.Empty, null);
    }

    public async Task Complete(Guid id, int status, string? location, string body, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        var cipher = protector.Protect(body, ResponseContext(id));
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            update platform.idempotency_key
            set status = {IdempotencyStatus.Completed}, response_status = {status}, response_protected = {cipher}, location = {location}, locked_until = null
            where id = {id}
            """, ct);
    }

    public async Task<StoredResponse?> FindCompleted(string actor, string key, string operation, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        var now = time.GetUtcNow();
        var existing = await db.Set<IdempotencyKey>().AsNoTracking()
            .FirstOrDefaultAsync(k => k.Actor == actor && k.Key == key && k.Operation == operation && k.Status == IdempotencyStatus.Completed && k.ExpiresAt > now, ct);
        if (existing is null) return null;
        var body = protector.Unprotect(existing.ResponseProtected ?? "", ResponseContext(existing.Id));
        return new StoredResponse(existing.ResponseStatus ?? StatusCodes.Status200OK, existing.Location, body);
    }

    public async Task Release(Guid id, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"delete from platform.idempotency_key where id = {id} and status = {IdempotencyStatus.InProgress}", ct);
    }
}

/// <summary>Очищення прострочених ключів (джоба Worker <c>platform-idempotency-purge</c>).</summary>
public interface IIdempotencyJobs
{
    /// <summary>Видаляє ключі з минулим <c>expires_at</c> пакетами по 1000. Повертає кількість.</summary>
    Task<int> Purge(CancellationToken ct = default);
}

public sealed class IdempotencyJobs(PlatformDbContext db, TimeProvider time) : IIdempotencyJobs
{
    public const int BatchSize = 1000;

    public async Task<int> Purge(CancellationToken ct = default)
    {
        var total = 0;
        while (true)
        {
            var now = time.GetUtcNow();
            // Відстежувані сутності, не ExecuteDelete: так само, як в усіх модулях (правило src/backend/CLAUDE.md).
            var batch = await db.Set<IdempotencyKey>().Where(k => k.ExpiresAt <= now).OrderBy(k => k.ExpiresAt).Take(BatchSize).ToListAsync(ct);
            if (batch.Count == 0) return total;
            db.RemoveRange(batch);
            await db.SaveChangesAsync(ct);
            total += batch.Count;
            db.ChangeTracker.Clear();
            if (batch.Count < BatchSize) return total;
        }
    }
}
