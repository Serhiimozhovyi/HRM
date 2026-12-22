using Hrm.Modules.Compensation.Domain;
using Hrm.Modules.Org.Contracts;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace Hrm.Modules.Compensation.Infrastructure;

/// <summary>
/// Єдине місце масового сирого SQL Compensation (ADR-0021, архітектурний тест): параметризований <c>delete</c> місяця знімка окладів і Npgsql <c>COPY</c> в
/// одній транзакції разом з відповідністю діапазону цього місяця, перерахунок відповідності для змінених ключів (посада, підприємство) чи всіх місяців і
/// ретенція. Значення сум у лог не потрапляють.
/// </summary>
internal sealed class CompBulkWriter(CompensationDbContext db, IMetricFacts org)
{
    /// <summary>Замок рядків знімка: побудова місяця й перерахунок відповідності діапазону не перетинаються.</summary>
    private const string MonthLock = "comp.salary_month";

    /// <summary>
    /// Замінює рядки місяця (відкритий місяць чи закриття): delete + COPY + <c>range_min</c> і <c>below_range</c> місяця в одній транзакції. Тож читачі
    /// (сигнали алертів, статистика) ніколи не бачать місяця без відповідності діапазону.
    /// </summary>
    public async Task ReplaceMonth(DateOnly month, IReadOnlyList<SalaryMonth> rows, CancellationToken ct)
    {
        var graded = await Graded(ct);
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            // Паралельні побудови того самого місяця (нічна джоба й ручний запуск) і перерахунок після імпорту не перетинаються: усе під замком транзакції.
            await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtext({MonthLock}))", ct);
            await db.Database.ExecuteSqlAsync($"delete from comp.salary_month where month = {month}", ct);
            var connection = (NpgsqlConnection)db.Database.GetDbConnection();
            await using (var writer = await connection.BeginBinaryImportAsync(
                             "COPY comp.salary_month (month, employment_id, person_id, department_id, enterprise_id, position_id, fte, salary_full_rate, range_min, below_range, long_absent, closed, built_at) FROM STDIN (FORMAT BINARY)", ct))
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
                    await writer.WriteAsync(r.LongAbsent, NpgsqlDbType.Boolean, ct);
                    await writer.WriteAsync(r.Closed, NpgsqlDbType.Boolean, ct);
                    await writer.WriteAsync(r.BuiltAt, NpgsqlDbType.TimestampTz, ct);
                }
                await writer.CompleteAsync(ct);
            }
            await Ranges(month, null, graded, ct);
            await tx.CommitAsync(ct);
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }

    /// <summary>
    /// Перерахунок <c>range_min</c> і <c>below_range</c> для всіх збережених місяців (<paramref name="keys"/> = null, нічна джоба) або лише для рядків змінених
    /// ключів (посада, підприємство; <see cref="Guid.Empty"/> замість підприємства — загальний діапазон посади, тобто всі підприємства) після імпорту.
    /// <paramref name="grades"/> — змінені діапазони за грейдом джерела <paramref name="source"/>: перераховуються посади цих грейдів.
    /// Окрема транзакція під замком знімка. Повертає кількість змінених рядків.
    /// </summary>
    public async Task<int> RecomputeRanges(IReadOnlyCollection<(Guid PositionId, Guid EnterpriseId)>? keys, CancellationToken ct,
        IReadOnlyCollection<(string Grade, Guid EnterpriseId)>? grades = null, string source = "")
    {
        var graded = await Graded(ct);
        if (keys is not null && grades is { Count: > 0 })
        {
            var byGrade = graded.Where(p => p.Source == source).ToLookup(p => p.Grade, p => p.PositionId);
            keys = [.. keys, .. grades.SelectMany(g => byGrade[g.Grade.ToLowerInvariant()].Select(p => (p, g.EnterpriseId)))];
        }
        if (keys is { Count: 0 }) return 0;
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtext({MonthLock}))", ct);
            var changed = await Ranges(null, keys, graded, ct);
            await tx.CommitAsync(ct);
            return changed;
        });
    }

    private sealed record GradedPosition(Guid PositionId, string Grade, string Source);

    /// <summary>Посади з грейдом (Org), грейд — у нижньому регістрі. Читаємо до транзакції: з'єднання Org — інше.</summary>
    private async Task<IReadOnlyList<GradedPosition>> Graded(CancellationToken ct) =>
        (await org.ListPositions(ct)).Where(p => !string.IsNullOrWhiteSpace(p.Grade)).Select(p => new GradedPosition(p.Id, p.Grade!.Trim().ToLowerInvariant(), p.Source)).ToList();

    /// <summary>
    /// Набором (без корельованого підзапиту на рядок): спершу чинний діапазон на кожну трійку (місяць, посада, підприємство) — <c>distinct on</c>, діапазон
    /// посади раніше за діапазон її грейду, підприємства — раніше за загальний, найпізніша <c>valid_from</c> не пізніше кінця місяця (TDD «Знімок окладів»); далі з'єднання з рядками знімка.
    /// Оновлюються лише змінені рядки.
    /// </summary>
    private Task<int> Ranges(DateOnly? month, IReadOnlyCollection<(Guid PositionId, Guid EnterpriseId)>? keys,
        IReadOnlyList<GradedPosition> graded, CancellationToken ct)
    {
        var parameters = new List<object>();
        var filter = new List<string>();
        if (month is { } m)
        {
            parameters.Add(new NpgsqlParameter("month", NpgsqlDbType.Date) { Value = m });
            filter.Add("s.month = @month");
        }
        parameters.Add(new NpgsqlParameter("gradedPositions", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = graded.Select(g => g.PositionId).ToArray() });
        parameters.Add(new NpgsqlParameter("gradedGrades", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = graded.Select(g => g.Grade).ToArray() });
        parameters.Add(new NpgsqlParameter("gradedSources", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = graded.Select(g => g.Source).ToArray() });
        var keysCte = "";
        if (keys is not null)
        {
            var list = keys.Distinct().ToList();
            parameters.Add(new NpgsqlParameter("positions", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = list.Select(k => k.PositionId).ToArray() });
            parameters.Add(new NpgsqlParameter("enterprises", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = list.Select(k => k.EnterpriseId).ToArray() });
            keysCte = "keys as (select * from unnest(@positions, @enterprises) as k(position_id, enterprise_id)),";
            filter.Add("exists (select 1 from keys k where k.position_id = s.position_id " +
                       "and (k.enterprise_id = '00000000-0000-0000-0000-000000000000'::uuid or k.enterprise_id = s.enterprise_id))");
        }
        var where = filter.Count == 0 ? "" : "where " + string.Join(" and ", filter);
        var sql = $"""
            with {keysCte}
            cells as (
                select distinct s.month, s.position_id, s.enterprise_id
                from comp.salary_month s
                {where}),
            active as (
                select r.position_id, r.enterprise_id, r.valid_from, r.id, r.min, false as by_grade
                from comp.salary_range r
                where r.replaced_at is null and r.position_id is not null
                union all
                select g.position_id, r.enterprise_id, r.valid_from, r.id, r.min, true
                from unnest(@gradedPositions, @gradedGrades, @gradedSources) as g(position_id, grade, source)
                join comp.salary_range r on r.replaced_at is null and r.position_id is null and lower(r.grade) = g.grade and r.source = g.source),
            eff as (
                select distinct on (c.month, c.position_id, c.enterprise_id) c.month, c.position_id, c.enterprise_id, r.min
                from cells c
                left join active r
                    on r.position_id = c.position_id
                   and (r.enterprise_id = c.enterprise_id or r.enterprise_id is null)
                   and r.valid_from <= (c.month + interval '1 month' - interval '1 day')::date
                order by c.month, c.position_id, c.enterprise_id, r.by_grade, (r.enterprise_id is null), r.valid_from desc, r.id desc)
            update comp.salary_month s
            set range_min = eff.min, below_range = coalesce(s.salary_full_rate < eff.min, false)
            from eff
            where s.month = eff.month and s.position_id = eff.position_id and s.enterprise_id = eff.enterprise_id
              and (s.range_min is distinct from eff.min or s.below_range <> coalesce(s.salary_full_rate < eff.min, false))
            """;
        return db.Database.ExecuteSqlRawAsync(sql, parameters, ct);
    }

    /// <summary>
    /// Замінює рядки ФОП частин (вид, місяць, підприємство) новими: delete + COPY. Викликається в транзакції імпорту під його замком.
    /// </summary>
    public async Task ReplacePayroll(IReadOnlyCollection<(string Kind, DateOnly Month, Guid EnterpriseId)> parts, IReadOnlyList<PayrollLine> rows, CancellationToken ct)
    {
        foreach (var (kind, month, enterprise) in parts)
            await db.Database.ExecuteSqlAsync($"delete from comp.payroll_line where kind = {kind} and month = {month} and enterprise_id = {enterprise}", ct);
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        await using var writer = await connection.BeginBinaryImportAsync(
            "COPY comp.payroll_line (id, kind, month, enterprise_id, department_id, position_id, article, amount, rate, people, import_id) FROM STDIN (FORMAT BINARY)", ct);
        foreach (var r in rows)
        {
            await writer.StartRowAsync(ct);
            await writer.WriteAsync(r.Id, NpgsqlDbType.Uuid, ct);
            await writer.WriteAsync(r.Kind, NpgsqlDbType.Varchar, ct);
            await writer.WriteAsync(r.Month, NpgsqlDbType.Date, ct);
            await writer.WriteAsync(r.EnterpriseId, NpgsqlDbType.Uuid, ct);
            await writer.WriteAsync(r.DepartmentId, NpgsqlDbType.Uuid, ct);
            if (r.PositionId is { } position) await writer.WriteAsync(position, NpgsqlDbType.Uuid, ct); else await writer.WriteNullAsync(ct);
            await writer.WriteAsync(r.Article, NpgsqlDbType.Varchar, ct);
            await writer.WriteAsync(r.Amount, NpgsqlDbType.Numeric, ct);
            if (r.Rate is { } rate) await writer.WriteAsync(rate, NpgsqlDbType.Numeric, ct); else await writer.WriteNullAsync(ct);
            if (r.People is { } people) await writer.WriteAsync(people, NpgsqlDbType.Integer, ct); else await writer.WriteNullAsync(ct);
            await writer.WriteAsync(r.ImportId, NpgsqlDbType.Uuid, ct);
        }
        await writer.CompleteAsync(ct);
    }

    /// <summary>Замінює премії й пільги частин (рік, підприємство): delete + COPY. Викликається в транзакції імпорту під його замком.</summary>
    public async Task ReplaceRewards(IReadOnlyCollection<(int Year, Guid EnterpriseId)> parts, IReadOnlyList<RewardLine> rows, CancellationToken ct)
    {
        foreach (var (year, enterprise) in parts)
            await db.Database.ExecuteSqlAsync($"delete from comp.reward_line where year = {year} and enterprise_id = {enterprise}", ct);
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        await using var writer = await connection.BeginBinaryImportAsync(
            "COPY comp.reward_line (id, year, enterprise_id, person_id, article, name, amount, import_id) FROM STDIN (FORMAT BINARY)", ct);
        foreach (var r in rows)
        {
            await writer.StartRowAsync(ct);
            await writer.WriteAsync(r.Id, NpgsqlDbType.Uuid, ct);
            await writer.WriteAsync(r.Year, NpgsqlDbType.Integer, ct);
            await writer.WriteAsync(r.EnterpriseId, NpgsqlDbType.Uuid, ct);
            await writer.WriteAsync(r.PersonId, NpgsqlDbType.Uuid, ct);
            await writer.WriteAsync(r.Article, NpgsqlDbType.Varchar, ct);
            await writer.WriteAsync(r.Name, NpgsqlDbType.Varchar, ct);
            await writer.WriteAsync(r.Amount, NpgsqlDbType.Numeric, ct);
            await writer.WriteAsync(r.ImportId, NpgsqlDbType.Uuid, ct);
        }
        await writer.CompleteAsync(ct);
    }

    /// <summary>Ретенція премій і пільг: роки до <paramref name="year"/> (виключно).</summary>
    public Task<int> PurgeRewardsBefore(int year, CancellationToken ct) => db.Database.ExecuteSqlAsync($"delete from comp.reward_line where year < {year}", ct);

    /// <summary>Ретенція ФОП: рядки місяців до <paramref name="before"/> (виключно). Повертає кількість рядків.</summary>
    public Task<int> PurgePayrollBefore(DateOnly before, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"delete from comp.payroll_line where month < {before}", ct);

    /// <summary>Ретенція знімка: місяці до <paramref name="before"/> (виключно). Повертає кількість місяців.</summary>
    public async Task<int> PurgeMonthsBefore(DateOnly before, CancellationToken ct)
    {
        var months = await db.Database.SqlQuery<DateOnly>($"select distinct month as \"Value\" from comp.salary_month where month < {before}").ToListAsync(ct);
        if (months.Count > 0) await db.Database.ExecuteSqlAsync($"delete from comp.salary_month where month < {before}", ct);
        return months.Count;
    }
}
