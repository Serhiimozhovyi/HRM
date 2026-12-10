using System.Diagnostics;
using Hrm.Modules.Recruiting.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Hrm.Modules.Recruiting.Application;

/// <summary>Залишок часу від моменту створення (спільний для кількох запитів, напр. усіх лічильників видів).</summary>
internal sealed class Deadline(TimeSpan limit)
{
    private readonly long _start = Stopwatch.GetTimestamp();

    public TimeSpan Remaining => limit - Stopwatch.GetElapsedTime(_start);
}

/// <summary>
/// Запити з бюджетом часу: власна транзакція, і перед кожним оператором <c>statement_timeout</c> = залишок бюджету (<c>set_config</c>
/// з <c>is_local</c>, тобто <c>SET LOCAL</c>). Не вклались — результат <c>TimedOut</c>, транзакція відкочується. Скасування самого
/// запиту (обрив з'єднання) не маскується під таймаут: <see cref="OperationCanceledException"/> летить далі.
/// </summary>
internal static class QueryBudget
{
    private sealed class Exhausted : Exception;

    public static async Task<(T? Value, bool TimedOut)> Run<T>(
        RecruitingDbContext db, Deadline deadline, TimeSpan? perStatement, Func<Func<Task>, Task<T>> body, CancellationToken ct)
    {
        if (deadline.Remaining <= TimeSpan.Zero) return (default, true);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        // Перед кожним оператором: менше з залишку загального бюджету й ліміту одного оператора.
        async Task Arm()
        {
            var remaining = deadline.Remaining;
            if (perStatement is { } single && single < remaining) remaining = single;
            var ms = (long)Math.Ceiling(remaining.TotalMilliseconds);
            if (ms <= 0) throw new Exhausted();
            var value = ms.ToString(System.Globalization.CultureInfo.InvariantCulture);
            await db.Database.ExecuteSqlInterpolatedAsync($"select set_config('statement_timeout', {value}, true)", ct);
        }

        try
        {
            await Arm();
            var result = await body(Arm);
            await transaction.CommitAsync(ct);
            return (result, false);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && (ex is Exhausted || IsStatementTimeout(ex)))
        {
            return (default, true);
        }
    }

    private static bool IsStatementTimeout(Exception ex) =>
        ex is PostgresException { SqlState: PostgresErrorCodes.QueryCanceled }
        || ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.QueryCanceled };
}
