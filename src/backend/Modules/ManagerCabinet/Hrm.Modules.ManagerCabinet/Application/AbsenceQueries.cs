using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;

namespace Hrm.Modules.ManagerCabinet.Application;

/// <summary>Налаштування секцій відсутностей з Settings; значення поза допустимими межами замінюються значеннями за замовчуванням.</summary>
internal static class AbsenceConfig
{
    public static async Task<int> MaxRangeDays(ISettings s, CancellationToken ct) =>
        CabinetMetrics.InRange(await s.Get(ManagerCabinetSettings.AbsenceMaxRangeDays, ManagerCabinetSettings.DefaultAbsenceMaxRangeDays, ct),
            1, 366, ManagerCabinetSettings.DefaultAbsenceMaxRangeDays);

    public static async Task<AbsenceOverlapRule> OverlapRule(ISettings s, CancellationToken ct) =>
        new(CabinetMetrics.InRange(await s.Get(ManagerCabinetSettings.OverlapMinGroup, ManagerCabinetSettings.DefaultOverlapMinGroup, ct),
                1, 1000, ManagerCabinetSettings.DefaultOverlapMinGroup),
            CabinetMetrics.InRange(await s.Get(ManagerCabinetSettings.OverlapPct, ManagerCabinetSettings.DefaultOverlapPct, ct),
                1, 100, ManagerCabinetSettings.DefaultOverlapPct));

    public static async Task<int> BalanceWarnDays(ISettings s, CancellationToken ct) =>
        CabinetMetrics.InRange(await s.Get(ManagerCabinetSettings.VacationBalanceWarnDays, ManagerCabinetSettings.DefaultVacationBalanceWarnDays, ct),
            1, 366, ManagerCabinetSettings.DefaultVacationBalanceWarnDays);
}

// ---- Календар відсутностей ----

public sealed record GetAbsencesQuery(Guid? DepartmentId, DateOnly? From, DateOnly? To) : IQuery<AbsencesDto>;

/// <summary>
/// Календар відсутностей (<c>manager.cabinet.read</c> + <c>manager.absence.read</c>): область — перетин вибраного піддерева з областю
/// <c>manager.absence.read</c>, порожній перетин для явно запитаного підрозділу — 404. Кожен перегляд — один запис у <c>audit.access_log</c>
/// (<c>ManagerAbsences</c>, id підрозділу, <c>view</c>), без переліку людей. Без жодного імпорту відсутностей — порожній стан, а не нулі.
/// </summary>
internal sealed class GetAbsencesHandler(
    CabinetAreaResolver resolver, CabinetSections sections, IAbsenceOverview absences, IAccessLog accessLog, ISettings settings, TimeProvider time)
    : IQueryHandler<GetAbsencesQuery, AbsencesDto>
{
    public const string AccessEntityType = "ManagerAbsences";

    public async Task<AbsencesDto> Handle(GetAbsencesQuery query, CancellationToken ct)
    {
        var area = await resolver.Resolve(query.DepartmentId, ct);
        var source = await resolver.Source(area, CabinetSections.AbsencePermission, ct);
        CabinetAreaResolver.EnsureVisible(area, source);

        var today = KyivTime.Today(time);
        var (from, to) = Range(query, today);
        var max = await AbsenceConfig.MaxRangeDays(settings, ct);
        if (to.DayNumber - from.DayNumber + 1 > max)
            throw new AppException("absence_range_too_long", $"Діапазон календаря не більший за {max} днів.", StatusCodes.Status400BadRequest);

        // Перегляд даних про відсутності (зокрема лікарняні) лишає слід без переліку людей: один запис на кожен переглянутий корінь
        // (підрозділ, якщо його вибрано явно; інакше кожен корінь області, у піддереві якого є підрозділи області дозволу).
        foreach (var rootId in ViewedRoots(area, source))
            await accessLog.Record(AccessEntityType, rootId, "view", ct);

        var warnDays = await AbsenceConfig.BalanceWarnDays(settings, ct);
        var (freshness, covered) = await sections.AbsenceFreshness(source.Ids, ct);
        if (!freshness.HasAnyImport || source.Ids.Count == 0)
            return new AbsencesDto(from, to, false, ManagerCabinetSettings.NoAbsencesMessage, freshness, [], 0, false, null, warnDays, []);

        // Лише підрозділи, чиє джерело має імпорт відсутностей; решта — partial у freshness.
        var calendar = await absences.ListAbsences(covered, from, to, 500, ct);
        var rule = await AbsenceConfig.OverlapRule(settings, ct);
        var overlaps = await absences.GetOverlaps(covered, from, to, rule, ct);

        var rows = calendar.Rows.Select(r => new AbsenceRowDto(r.PersonId, r.FullName, r.DepartmentId, r.DepartmentName, r.PositionName,
            r.Intervals.Select(i => new AbsenceIntervalDto(i.Kind, i.Start, i.End, i.Planned)).ToList(), r.AnnualDaysLeft,
            r.AnnualDaysLeft is { } left && left >= warnDays)).ToList();
        return new AbsencesDto(from, to, true, null, freshness, rows, calendar.PeopleTotal, calendar.Truncated, calendar.BalanceAsOf, warnDays,
            overlaps.Select(o => new AbsenceConflictDto(o.DepartmentId, o.DepartmentName, o.PositionName, o.From, o.To, o.PeakAbsent, o.GroupSize)).ToList());
    }

    /// <summary>Підрозділи для запису в журнал доступу: явно вибраний або корені області, що мають підрозділи в області дозволу.</summary>
    private static IReadOnlyList<Guid> ViewedRoots(CabinetArea area, SourceScope source)
    {
        if (area.SelectedId is { } id) return [id];
        return area.Roots.Where(root => area.Tree.Any(d => source.Ids.Contains(d.Id) && d.Path.StartsWith(root.Path, StringComparison.Ordinal)))
            .Select(root => root.Id).ToList();
    }

    public const int MinYear = 2000;
    public const int MaxYear = 2100;

    /// <summary>За замовчуванням поточний місяць (за Києвом); одна з меж — решта місяця цієї дати. Роки — 2000…2100, інакше 400.</summary>
    private static (DateOnly From, DateOnly To) Range(GetAbsencesQuery query, DateOnly today)
    {
        foreach (var date in new[] { query.From, query.To })
            if (date is { } d && (d.Year < MinYear || d.Year > MaxYear))
                throw new AppException("absence_bad_range", $"Дата діапазону має бути між {MinYear} і {MaxYear} роками.", StatusCodes.Status400BadRequest);
        static DateOnly MonthStart(DateOnly d) => new(d.Year, d.Month, 1);
        static DateOnly MonthEnd(DateOnly d) => MonthStart(d).AddMonths(1).AddDays(-1);
        var from = query.From ?? MonthStart(query.To ?? today);
        var to = query.To ?? MonthEnd(query.From ?? today);
        if (to < from) throw new AppException("absence_bad_range", "Кінець діапазону раніше за початок.", StatusCodes.Status400BadRequest);
        return (from, to);
    }
}

// ---- Найближчі строки ----

public sealed record GetDeadlinesQuery(Guid? DepartmentId, int? Days) : IQuery<DeadlinesDto>;

/// <summary>
/// «Найближчі строки» (<c>manager.cabinet.read</c> + <c>manager.team.read</c>): кінець випробувального терміну (справа Onboarding має
/// пріоритет над полем Org для тієї самої особи й видна лише в області <c>onboarding.case.read</c>), кінець строкового договору й вихід з
/// довгої підтвердженої відсутності (лише з <c>manager.absence.read</c>; без виду й причини).
/// </summary>
internal sealed class GetDeadlinesHandler(
    CabinetAreaResolver resolver, CabinetSections sections, IOrgOverview org, IAbsenceOverview absences, ISettings settings, TimeProvider time)
    : IQueryHandler<GetDeadlinesQuery, DeadlinesDto>
{
    private const int MaxItems = 500;

    public async Task<DeadlinesDto> Handle(GetDeadlinesQuery query, CancellationToken ct)
    {
        var area = await resolver.Resolve(query.DepartmentId, ct);
        var team = await resolver.Source(area, ManagerCabinetModule.TeamRead, ct);
        CabinetAreaResolver.EnsureVisible(area, team);

        var days = query.Days ?? CabinetMetrics.InRange(
            await settings.Get(ManagerCabinetSettings.DeadlineDays, ManagerCabinetSettings.DefaultDeadlineDays, ct), 1, 366, ManagerCabinetSettings.DefaultDeadlineDays);
        if (days is < 1 or > 366)
            throw new AppException("deadline_bad_days", "Горизонт строків: від 1 до 366 днів.", StatusCodes.Status400BadRequest);
        var from = KyivTime.Today(time);
        var to = from.AddDays(days);

        var structure = await org.GetDataFreshness(team.Ids, OrgDataset.Structure, ct);
        var items = new List<DeadlineDto>();
        if (team.Ids.Count > 0)
        {
            // Справа адаптації тієї ж особи перекриває випробувальний з Org (навіть якщо дата справи поза горизонтом).
            var cases = ((await sections.Newcomers(area, false, ct)) ?? []).Where(c => team.Ids.Contains(c.DepartmentId)).ToList();
            var overridden = cases.Where(c => c.PersonId is not null && c.ProbationEndDate is not null).Select(c => c.PersonId!.Value).ToHashSet();

            foreach (var d in await org.ListEmploymentDeadlines(team.Ids, from, to, ct))
            {
                if (d.Kind == EmploymentDeadlineKind.ProbationEnd && overridden.Contains(d.PersonId)) continue;
                items.Add(new DeadlineDto(d.Kind == EmploymentDeadlineKind.ProbationEnd ? DeadlineKinds.ProbationEnd : DeadlineKinds.ContractEnd,
                    d.PersonId, d.FullName, d.DepartmentName, d.PositionName, d.Date));
            }
            foreach (var c in cases.Where(c => c.ProbationEndDate is { } end && end >= from && end <= to))
                items.Add(new DeadlineDto(DeadlineKinds.ProbationEnd, c.PersonId, c.NewcomerName, c.DepartmentName, c.PositionName, c.ProbationEndDate!.Value));
        }

        // Останній робочий день працівників, що звільняються (справа Onboarding, лише факт і дата).
        foreach (var e in (await sections.UpcomingExits(area, from, to, ct)).Where(e => team.Ids.Contains(e.DepartmentId)))
            items.Add(new DeadlineDto(DeadlineKinds.LastWorkingDay, e.PersonId, e.FullName, e.DepartmentName, e.PositionName, e.LastDay));

        // Виходи з довгих відсутностей: імена показуємо лише там, де вони й так доступні (команда), а відсутності — лише в області дозволу.
        AbsenceFreshnessDto? absenceFreshness = null;
        if (await sections.AbsencesAvailable(ct))
        {
            var absenceSource = await resolver.Source(area, CabinetSections.AbsencePermission, ct);
            var ids = absenceSource.Ids.Where(team.Ids.Contains).ToHashSet();
            IReadOnlyList<Guid> covered;
            (absenceFreshness, covered) = await sections.AbsenceFreshness(ids, ct);
            ids = covered.ToHashSet();
            if (ids.Count > 0 && absenceFreshness.HasAnyImport)
            {
                var minDays = CabinetMetrics.InRange(
                    await settings.Get(ManagerCabinetSettings.LongAbsenceDays, ManagerCabinetSettings.DefaultLongAbsenceDays, ct), 1, 366,
                    ManagerCabinetSettings.DefaultLongAbsenceDays);
                foreach (var r in await absences.ListReturns(ids, from, to, minDays, ct))
                    items.Add(new DeadlineDto(DeadlineKinds.AbsenceReturn, r.PersonId, r.FullName, r.DepartmentName, r.PositionName, r.ReturnOn));
            }
        }

        var ordered = items.OrderBy(i => i.Date).ThenBy(i => i.Kind, StringComparer.Ordinal).ThenBy(i => i.FullName, StringComparer.Ordinal)
            .ThenBy(i => i.PersonId).ToList();
        return new DeadlinesDto(from, to, days, ordered.Count > MaxItems, new DataFreshnessDto(new FreshnessDto(structure.ImportedAt), absenceFreshness),
            ordered.Take(MaxItems).ToList());
    }
}

public static class DeadlineKinds
{
    public const string ProbationEnd = "probation_end";
    public const string ContractEnd = "contract_end";
    public const string AbsenceReturn = "absence_return";
    public const string LastWorkingDay = "last_working_day";
}
