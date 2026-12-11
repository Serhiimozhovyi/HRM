using Hrm.Modules.Compensation.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace Hrm.Modules.Compensation.Infrastructure;

/// <summary>
/// Єдине місце масового сирого SQL Compensation (ADR-0021, архітектурний тест): параметризований <c>delete</c> місяця знімка окладів і Npgsql <c>COPY</c> в
/// одній транзакції, перерахунок відповідності діапазону для всіх збережених місяців і ретенція. Значення сум у лог не потрапляють.
/// </summary>
internal sealed class CompBulkWriter(CompensationDbContext db)
{
    /// <summary>Замінює рядки місяця (відкритий місяць чи закриття): delete + COPY в одній транзакції.</summary>
    public async Task ReplaceMonth(DateOnly month, IReadOnlyList<SalaryMonth> rows, CancellationToken ct)
    {
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            // Паралельні побудови того самого місяця (нічна джоба й ручний запуск) не перетинаються: delete + COPY під замком транзакції.
            await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtext('comp.salary_month'))", ct);
            await db.Database.ExecuteSqlAsync($"delete from comp.salary_month where month = {month}", ct);
            var connection = (NpgsqlConnection)db.Database.GetDbConnection();
            await using (var writer = await connection.BeginBinaryImportAsync(
                             "COPY comp.salary_month (month, employment_id, person_id, department_id, enterprise_id, position_id, fte, salary_full_rate, range_min, below_range, closed, built_at) FROM STDIN (FORMAT BINARY)", ct))
            {
                foreach (var r in rows)
                {
                    await writer.StartRowAsync(ct);
                    await writer.WriteAsync(r.Month, NpgsqlDbType.Date, ct);
                    await writer.WriteAsync(r.EmploymentId, NpgsqlDbType.Uuid, ct);
                    await writer.WriteAsync(r.PersonId, NpgsqlDbType.Uuid, ct);
                    await writer.WriteAsync(r.DepartmentId, NpgsqlDbType.Uuid, ct);
                    await writer.WriteAsync(r.EnterpriseId, NpgsqlDbType.Uuid, ct);
                    await writer.WriteAsync(r.PositionId, NpgsqlDbType.Uuid, ct);
                    await writer.WriteAsync(r.Fte, NpgsqlDbType.Numeric, ct);
                    if (r.SalaryFullRate is { } salary) await writer.WriteAsync(salary, NpgsqlDbType.Numeric, ct); else await writer.WriteNullAsync(ct);
                    if (r.RangeMin is { } min) await writer.WriteAsync(min, NpgsqlDbType.Numeric, ct); else await writer.WriteNullAsync(ct);
                    await writer.WriteAsync(r.BelowRange, NpgsqlDbType.Boolean, ct);
                    await writer.WriteAsync(r.Closed, NpgsqlDbType.Boolean, ct);
                    await writer.WriteAsync(r.BuiltAt, NpgsqlDbType.TimestampTz, ct);
                }
                await writer.CompleteAsync(ct);
            }
            await tx.CommitAsync(ct);
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }

    /// <summary>
    /// Мінімум діапазону й ознака «нижче діапазону» для всіх збережених місяців (TDD «Знімок окладів»): чинний діапазон посади — спершу підприємства, потім
    /// загальний — з найпізнішою датою початку не пізніше кінця місяця. Оновлюються лише змінені рядки. Повертає їх кількість.
    /// </summary>
    public Task<int> RecomputeRanges(CancellationToken ct) =>
        db.Database.ExecuteSqlRawAsync("""
            with m as (
                select s.month, s.employment_id,
                       (select r.min from comp.salary_range r
                        where r.replaced_at is null and r.position_id = s.position_id
                          and (r.enterprise_id = s.enterprise_id or r.enterprise_id is null)
                          and r.valid_from <= (s.month + interval '1 month' - interval '1 day')::date
                        order by (r.enterprise_id is null), r.valid_from desc
                        limit 1) as range_min
                from comp.salary_month s)
            update comp.salary_month s
            set range_min = m.range_min, below_range = coalesce(s.salary_full_rate < m.range_min, false)
            from m
            where s.month = m.month and s.employment_id = m.employment_id
              and (s.range_min is distinct from m.range_min or s.below_range <> coalesce(s.salary_full_rate < m.range_min, false))
            """, ct);

    /// <summary>Ретенція знімка: місяці до <paramref name="before"/> (виключно). Повертає кількість місяців.</summary>
    public async Task<int> PurgeMonthsBefore(DateOnly before, CancellationToken ct)
    {
        var months = await db.Database.SqlQuery<DateOnly>($"select distinct month as \"Value\" from comp.salary_month where month < {before}").ToListAsync(ct);
        if (months.Count > 0) await db.Database.ExecuteSqlAsync($"delete from comp.salary_month where month < {before}", ct);
        return months.Count;
    }
}
