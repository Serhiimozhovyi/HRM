using System.Data.Common;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace Hrm.Modules.Reports.Infrastructure;

/// <summary>Таблиця знімка, над якою рахується метрика.</summary>
public enum MetricBase { Employment, Staffing, Vacancy }

/// <summary>Фільтри метрики (null — без фільтра). Текстові виміри: значення коду або <c>unknown</c> (порожнє значення).</summary>
public sealed record MetricFilters(
    Guid? DepartmentId = null, Guid? EnterpriseId = null, string? Segment = null, string? Function = null, Guid? PositionId = null, string? Category = null,
    string? EmploymentType = null)
{
    public bool Any => DepartmentId is not null || EnterpriseId is not null || Segment is not null || Function is not null || PositionId is not null
                       || Category is not null || EmploymentType is not null;
}

/// <summary>Клітинка розрізу за підрозділом: id і шлях-сегмент (id без дефісів).</summary>
public sealed record DepartmentCell(Guid Id);

/// <summary>
/// Набір рядків знімка для запиту метрики: місяці, область (за поточним деревом Org), фільтри й ключ клітинки розрізу. <see cref="Complement"/> — рядки
/// області поза фільтрами (для приховування доповнення).
/// </summary>
public sealed record RowSet(
    MetricBase Base, IReadOnlyList<DateOnly> Months, bool Unrestricted, IReadOnlyCollection<Guid> Scope, MetricFilters Filters, string Cut,
    IReadOnlyList<DepartmentCell>? Cells = null, bool Complement = false);

/// <summary>Рядок лічильників різних осіб з <c>GROUPING SETS</c>: (клітинка, складова, місяць), (клітинка, складова, квартал), (клітинка, складова), (клітинка).</summary>
public sealed record CountRow(string Cell, string? Comp, DateOnly? Month, DateOnly? Quarter, int Subjects, long Extra, bool AllComps, bool ByMonth, bool ByQuarter);

/// <summary>
/// SQL метрик над знімками (ADR-0022, «Рахує SQL»): рядки знімка в пам'ять не читаються, повертаються значення клітинок і лічильники різних осіб.
/// Усі значення — параметри; фрагменти SQL (вимір, розріз, складова) — лише з білого списку цього класу.
/// </summary>
internal sealed class MetricSql(ReportsDbContext db)
{
    private static string Dim(MetricBase b, string dim) => (b, dim) switch
    {
        (MetricBase.Employment, "enterprise") => "b.enterprise_id",
        (MetricBase.Employment, "segment") => "b.segment",
        (MetricBase.Employment, "function") => "b.function",
        (MetricBase.Employment, "category") => "b.category",
        (MetricBase.Employment, "position") => "b.position_id",
        (MetricBase.Employment, "employment_type") => "b.employment_type",
        (MetricBase.Staffing, "enterprise") => "coalesce(dm.enterprise_id, '00000000-0000-0000-0000-000000000000'::uuid)",
        (MetricBase.Staffing, "segment") => "en.segment",
        (MetricBase.Staffing, "function") => "pm.function",
        (MetricBase.Staffing, "category") => "pm.category",
        (MetricBase.Staffing, "position") => "b.position_id",
        (MetricBase.Vacancy, "enterprise") => "b.enterprise_id",
        (MetricBase.Vacancy, "segment") => "en.segment",
        _ => "null::text"
    };

    private static string Table(MetricBase b) => b switch
    {
        MetricBase.Employment => "reports.employment_month",
        MetricBase.Staffing => "reports.staffing_month",
        _ => "reports.vacancy_month"
    };

    public static string Hex(Guid id) => id.ToString("N");

    /// <summary>
    /// Ключ текстового виміру: нижній регістр, порожнє — <c>unknown</c>. Категорія посади зберігається як в імпорті (з великої літери), коди сегмента й
    /// функції — у нижньому регістрі; фільтр приходить у нижньому регістрі (<c>MetricService</c>), тож порівняння однакове для всіх.
    /// </summary>
    private static string TextKey(MetricBase b, string dim) => $"lower(coalesce({Dim(b, dim)}, 'unknown'))";

    /// <summary>Ключ клітинки «разом» (<see cref="Domain.GridSuppression.Total"/>).</summary>
    private const string Total = "'" + Domain.GridSuppression.Total + "'";

    /// <summary>Ключ клітинки «решта» (<see cref="Domain.GridSuppression.Rest"/>).</summary>
    private const string Rest = "'" + Domain.GridSuppression.Rest + "'";

    /// <summary>
    /// CTE <c>r</c>: рядки набору з колонкою <c>cell</c>. Розріз <c>department</c>: спершу маленька мапа (місяць, підрозділ) → клітинка з дерева місяця
    /// (<c>cm</c>, LIKE лише над <c>department_month</c> місяців запиту), далі хеш-з'єднання рядків знімка за (місяць, підрозділ). Рядки поза клітинками —
    /// клітинка <see cref="Domain.GridSuppression.Rest"/>. Текстові виміри порівнюються й групуються без урахування регістру (<c>lower</c>).
    /// </summary>
    private static string Cte(RowSet s, List<NpgsqlParameter> p)
    {
        var sb = new StringBuilder();
        var byDepartment = !s.Complement && s.Cut == "department";
        var cell = s.Complement ? Total : s.Cut switch
        {
            "none" => Total,
            "enterprise" or "position" => $"{Dim(s.Base, s.Cut)}::text",
            "department" => $"coalesce(cm.cell_id::text, {Rest})",
            "segment" or "function" or "category" or "employment_type" => TextKey(s.Base, s.Cut),
            _ => throw new ArgumentException("cut")
        };
        if (byDepartment)
        {
            sb.Append("cm as (select dm.month, dm.department_id, c.id as cell_id from reports.department_month dm ")
              .Append("join unnest(@cids, @chex) as c(id, hex) on dm.path like '%/' || c.hex || '/%' where dm.month = any(@months)), ");
            p.Add(new NpgsqlParameter("cids", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = s.Cells!.Select(c => c.Id).ToArray() });
            p.Add(new NpgsqlParameter("chex", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = s.Cells!.Select(c => Hex(c.Id)).ToArray() });
        }
        sb.Append("r as (select b.*, ").Append(cell).Append(" as cell from ").Append(Table(s.Base)).Append(" b ");
        sb.Append("left join reports.department_month dm on dm.month = b.month and dm.department_id = b.department_id ");
        if (s.Base == MetricBase.Staffing)
            sb.Append("left join reports.position_month pm on pm.month = b.month and pm.position_id = b.position_id ")
              .Append("left join reports.enterprise_month en on en.month = b.month and en.enterprise_id = dm.enterprise_id ");
        if (s.Base == MetricBase.Vacancy)
            sb.Append("left join reports.enterprise_month en on en.month = b.month and en.enterprise_id = b.enterprise_id ");
        if (byDepartment) sb.Append("left join cm on cm.month = b.month and cm.department_id = b.department_id ");
        sb.Append("where b.month = any(@months) and (@unr or b.department_id = any(@scope)) ");
        p.Add(new NpgsqlParameter("months", NpgsqlDbType.Array | NpgsqlDbType.Date) { Value = s.Months.ToArray() });
        p.Add(new NpgsqlParameter("unr", NpgsqlDbType.Boolean) { Value = s.Unrestricted });
        p.Add(new NpgsqlParameter("scope", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = s.Scope.ToArray() });

        var f = s.Filters;
        var conditions = new List<string>();
        if (f.DepartmentId is { } d)
        {
            conditions.Add("coalesce(dm.path, '') like @fpath");
            p.Add(new NpgsqlParameter("fpath", NpgsqlDbType.Text) { Value = $"%/{Hex(d)}/%" });
        }
        void Uuid(Guid? value, string dim, string name)
        {
            if (value is not { } v) return;
            conditions.Add($"{Dim(s.Base, dim)} = @{name}");
            p.Add(new NpgsqlParameter(name, NpgsqlDbType.Uuid) { Value = v });
        }
        void Text(string? value, string dim, string name)
        {
            if (value is null) return;
            conditions.Add($"{TextKey(s.Base, dim)} = @{name}");
            p.Add(new NpgsqlParameter(name, NpgsqlDbType.Text) { Value = value });
        }
        Uuid(f.EnterpriseId, "enterprise", "fent");
        Uuid(f.PositionId, "position", "fpos");
        Text(f.Segment, "segment", "fseg");
        Text(f.Function, "function", "ffun");
        Text(f.Category, "category", "fcat");
        Text(f.EmploymentType, "employment_type", "ftype");
        if (conditions.Count > 0)
        {
            var all = string.Join(" and ", conditions);
            sb.Append(s.Complement ? $"and not ({all}) " : $"and {all} ");
        }
        sb.Append(')');
        return sb.ToString();
    }

    private async Task<List<T>> Query<T>(RowSet set, string body, IEnumerable<NpgsqlParameter> extra, Func<DbDataReader, T> map, CancellationToken ct)
    {
        var p = new List<NpgsqlParameter>();
        var sql = "with " + Cte(set, p) + body;
        p.AddRange(extra);
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        var opened = false;
        if (connection.State != System.Data.ConnectionState.Open)
        {
            await db.Database.OpenConnectionAsync(ct);
            opened = true;
        }
        try
        {
            await using var cmd = new NpgsqlCommand(sql, connection);
            cmd.Parameters.AddRange(p.ToArray());
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            var result = new List<T>();
            while (await reader.ReadAsync(ct)) result.Add(map(reader));
            return result;
        }
        finally
        {
            if (opened) await db.Database.CloseConnectionAsync();
        }
    }

    private static NpgsqlParameter Date(string name, DateOnly value) => new(name, NpgsqlDbType.Date) { Value = value };
    private static NpgsqlParameter Int(string name, int value) => new(name, NpgsqlDbType.Integer) { Value = value };

    /// <summary>Чисельність (різні особи) і Σ FTE рядків, активних на кінець місяця <paramref name="last"/>.</summary>
    public Task<List<(string Cell, int People, decimal Fte)>> Headcount(RowSet set, DateOnly last, CancellationToken ct) =>
        Query(set, """
            select cell, count(distinct person_id) filter (where active_end and month = @last)::int,
                   coalesce(sum(fte) filter (where active_end and month = @last), 0)::numeric
            from r group by cell
            """, [Date("last", last)], r => (r.GetString(0), r.GetInt32(1), r.GetDecimal(2)), ct);

    /// <summary>Σ_осіб |∪ днів активності| за клітинкою (дні особи об'єднуються <c>range_agg</c>).</summary>
    public Task<List<(string Cell, long Days)>> PersonDays(RowSet set, CancellationToken ct) =>
        Query(set, """
            , p as (select cell, person_id, (select sum(upper(x) - lower(x)) from unnest(range_agg(daterange(active_from, active_to, '[]'))) x) as d
                    from r group by cell, person_id)
            select cell, coalesce(sum(d), 0)::bigint from p group by cell
            """, [], r => (r.GetString(0), r.GetInt64(1)), ct);

    /// <summary>
    /// Лічильники різних осіб за складовими з підперіодами. <paramref name="kind"/>: <c>exit_kind</c> (звільнення за видом), <c>exit_reason</c> (за причиною,
    /// невідома — <c>undisclosed</c>), <c>leaver</c> (усі звільнені), <c>absent</c> (особи з днями відсутності),
    /// <c>overtime</c> (з понаднормовими), <c>overtime_known</c> (є в табелі). <see cref="CountRow.Extra"/> — різні пари (особа, день звільнення) для
    /// звільнень і Σ днів відсутності для <c>absent</c>.
    /// </summary>
    public Task<List<CountRow>> SubjectCounts(RowSet set, string kind, CancellationToken ct)
    {
        var (comp, cond, extra) = kind switch
        {
            "exit_kind" => ("coalesce(exit_kind, 'unknown')", "left_on is not null", "count(distinct (person_id, left_on))"),
            "exit_reason" => ("coalesce(exit_reason, 'undisclosed')", "left_on is not null", "count(distinct (person_id, left_on))"),
            "leaver" => ("'leavers_years'", "left_on is not null", "count(distinct (person_id, left_on))"),
            "absent" => ("'rate'", "absent_days > 0", "sum(absent_days)"),
            "overtime" => ("'with'", "overtime_hours > 0", "count(*)"),
            "overtime_known" => ("'known'", "overtime_hours is not null", "count(*)"),
            _ => throw new ArgumentException("kind")
        };
        return Query(set, $"""
            , x as (select cell, {comp} as comp, month, date_trunc('quarter', month)::date as q, person_id, left_on, absent_days from r where {cond})
            select cell, comp, month, q, count(distinct person_id)::int, coalesce({extra}, 0)::bigint,
                   grouping(comp)::int, grouping(month)::int, grouping(q)::int
            from x group by grouping sets ((cell, comp, month), (cell, comp, q), (cell, comp), (cell))
            """, [], r => new CountRow(r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1),
                r.IsDBNull(2) ? null : r.GetFieldValue<DateOnly>(2), r.IsDBNull(3) ? null : r.GetFieldValue<DateOnly>(3),
                r.GetInt32(4), r.GetInt64(5), r.GetInt32(6) == 1, r.GetInt32(7) == 0, r.GetInt32(8) == 0), ct);
    }

    /// <summary>Σ активних днів і Σ днів відсутності (рівень відсутностей); різні особи з довгою відсутністю на кінець <paramref name="last"/>.</summary>
    public Task<List<(string Cell, long ActiveDays, long AbsentDays, int Long)>> Absence(RowSet set, DateOnly last, CancellationToken ct) =>
        Query(set, """
            select cell, coalesce(sum(active_to - active_from + 1), 0)::bigint, coalesce(sum(absent_days), 0)::bigint,
                   count(distinct person_id) filter (where month = @last and long_absence_end)::int
            from r group by cell
            """, [Date("last", last)], r => (r.GetString(0), r.GetInt64(1), r.GetInt64(2), r.GetInt32(3)), ct);

    /// <summary>Σ годин понад норму й кількість пар (особа, місяць) у табелі; клітинка без табеля — жодного рядка.</summary>
    public Task<List<(string Cell, decimal Hours, long People)>> Overtime(RowSet set, CancellationToken ct) =>
        Query(set, "select cell, sum(overtime_hours)::numeric, count(distinct (person_id, month))::bigint from r where overtime_hours is not null group by cell", [],
            r => (r.GetString(0), r.GetDecimal(1), r.GetInt64(2)), ct);

    /// <summary>
    /// Рання плинність: когорта — особи зі справжнім прийомом у [<paramref name="cohortFrom"/>, <paramref name="cohortTo"/>] (найраніший прийом, клітинка
    /// відносин прийому); рано вибули — звільнення особи (будь-де) не пізніше <paramref name="earlyLeaveDays"/> днів від прийому.
    /// </summary>
    public Task<List<(string Cell, int Cohort, int Early)>> EarlyTurnover(
        RowSet set, DateOnly cohortFrom, DateOnly cohortTo, DateOnly leftFromMonth, DateOnly last, int earlyLeaveDays, CancellationToken ct) =>
        Query(set, """
            , h as (select distinct on (person_id) person_id, cell, hired_on from r
                    where hired_on between @cfrom and @cto order by person_id, hired_on)
            , l as (select distinct person_id, left_on from reports.employment_month
                    where left_on is not null and month between @lfrom and @last and person_id in (select person_id from h))
            select h.cell, count(*)::int,
                   count(*) filter (where exists (select 1 from l where l.person_id = h.person_id and l.left_on >= h.hired_on and l.left_on <= h.hired_on + @eld))::int
            from h group by h.cell
            """, [Date("cfrom", cohortFrom), Date("cto", cohortTo), Date("lfrom", leftFromMonth), Date("last", last), Int("eld", earlyLeaveDays)],
            r => (r.GetString(0), r.GetInt32(1), r.GetInt32(2)), ct);

    /// <summary>
    /// Середній стаж звільнених періоду на день звільнення, років; особа з кількома відносинами в клітинці рахується один раз. Стажу тих, хто працює, немає
    /// навмисно: різниця середніх сусідніх місяців відкриває стаж однієї людини, що пішла.
    /// </summary>
    public Task<List<(string Cell, decimal Years)>> LeaversTenure(RowSet set, CancellationToken ct) =>
        Query(set, """
            , l as (select cell, person_id, left_on, min(tenure_start) as since from r where left_on is not null group by cell, person_id, left_on)
            select cell, avg((left_on - since) / 365.25)::numeric from l group by cell
            """, [], r => (r.GetString(0), r.GetDecimal(1)), ct);

    /// <summary>Укомплектованість за місяцями набору (для <c>staffing_deficit</c>).</summary>
    public Task<List<(string Cell, DateOnly Month, decimal Filled, decimal Rate)>> StaffingByMonth(RowSet set, CancellationToken ct) =>
        Query(set, "select cell, month, coalesce(sum(filled_fte), 0)::numeric, coalesce(sum(rate), 0)::numeric from r group by cell, month", [],
            r => (r.GetString(0), r.GetFieldValue<DateOnly>(1), r.GetDecimal(2), r.GetDecimal(3)), ct);

    /// <summary>Власні ставки підрозділів за місяцями (без підпорядкованих).</summary>
    public Task<List<(Guid Department, DateOnly Month, decimal Filled, decimal Rate)>> OwnStaffing(RowSet set, CancellationToken ct) =>
        Query(set, "select department_id, month, coalesce(sum(filled_fte), 0)::numeric, coalesce(sum(rate), 0)::numeric from r group by department_id, month", [],
            r => (r.GetGuid(0), r.GetFieldValue<DateOnly>(1), r.GetDecimal(2), r.GetDecimal(3)), ct);

    /// <summary>Власні працівники підрозділів: Σ днів активності, звільнення (різні пари особа × день) усі й з місяця <paramref name="recentFrom"/>.</summary>
    public Task<List<(Guid Department, long Days, int Exits, int Recent)>> OwnTurnover(RowSet set, DateOnly recentFrom, CancellationToken ct) =>
        Query(set, """
            , p as (select department_id, person_id, (select sum(upper(x) - lower(x)) from unnest(range_agg(daterange(active_from, active_to, '[]'))) x) as d
                    from r group by department_id, person_id)
            , d as (select department_id, sum(d)::bigint as days from p group by department_id)
            , e as (select department_id, count(distinct (person_id, left_on))::int as exits,
                           (count(distinct (person_id, left_on)) filter (where month >= @recent))::int as recent
                    from r where left_on is not null group by department_id)
            select d.department_id, coalesce(d.days, 0), coalesce(e.exits, 0), coalesce(e.recent, 0) from d left join e on e.department_id = d.department_id
            """, [Date("recent", recentFrom)], r => (r.GetGuid(0), r.GetInt64(1), r.GetInt32(2), r.GetInt32(3)), ct);

    /// <summary>Ставки людей у тривалій відсутності на кінець місяця <paramref name="last"/>.</summary>
    public Task<List<(string Cell, decimal Held)>> HeldRates(RowSet set, DateOnly last, CancellationToken ct) =>
        Query(set, "select cell, coalesce(sum(held_fte), 0)::numeric from r where month = @last group by cell", [Date("last", last)],
            r => (r.GetString(0), r.GetDecimal(1)), ct);

    /// <summary>Укомплектованість: Σ зайнятих, Σ ставок і Σ понад ставку місяця <paramref name="last"/>.</summary>
    public Task<List<(string Cell, decimal Filled, decimal Rate, decimal Over)>> Staffing(RowSet set, DateOnly last, CancellationToken ct) =>
        Query(set, """
            select cell, coalesce(sum(filled_fte), 0)::numeric, coalesce(sum(rate), 0)::numeric,
                   coalesce(sum(greatest(active_fte - rate, 0)), 0)::numeric
            from r where month = @last group by cell
            """, [Date("last", last)], r => (r.GetString(0), r.GetDecimal(1), r.GetDecimal(2), r.GetDecimal(3)), ct);

    /// <summary>Вакансії, відкриті на кінець <paramref name="last"/>: кількість, ставок до закриття, середній вік, з віком ≥ 60 і ≥ 90 днів.</summary>
    public Task<List<(string Cell, int Open, int Openings, decimal? AvgAge, int Over60, int Over90)>> Vacancies(RowSet set, DateOnly last, CancellationToken ct) =>
        Query(set, """
            select cell, count(*)::int, coalesce(sum(greatest(openings - hired, 0)), 0)::int, avg(age_days_end)::numeric,
                   (count(*) filter (where age_days_end >= 60))::int, (count(*) filter (where age_days_end >= 90))::int
            from r where month = @last and open_end group by cell
            """, [Date("last", last)], r => (r.GetString(0), r.GetInt32(1), r.GetInt32(2), r.IsDBNull(3) ? (decimal?)null : r.GetDecimal(3), r.GetInt32(4), r.GetInt32(5)), ct);
}
