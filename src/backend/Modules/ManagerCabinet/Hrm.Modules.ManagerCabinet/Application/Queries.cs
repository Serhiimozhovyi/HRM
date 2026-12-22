using System.Security.Cryptography;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Development.Contracts;
using Hrm.Modules.ManagerCabinet.Endpoints;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Hrm.Platform.Work;
using Microsoft.AspNetCore.DataProtection;

namespace Hrm.Modules.ManagerCabinet.Application;

// ---- Область й шапка ----

public sealed record GetScopeQuery : IQuery<ScopeDto>;

internal sealed class GetScopeHandler(
    CabinetAreaResolver resolver, CabinetSections sections, IOrgOverview org, ICurrentUser user, IFeatureToggles toggles)
    : IQueryHandler<GetScopeQuery, ScopeDto>
{
    public async Task<ScopeDto> Handle(GetScopeQuery query, CancellationToken ct)
    {
        var area = await resolver.Resolve(null, ct);
        var treeIds = area.Tree.Select(d => d.Id).ToList();
        var freshness = await org.GetDataFreshness(treeIds, OrgDataset.Structure, ct);
        // Давність відсутностей — лише з manager.absence.read (і тоглом секцій), за областю цього дозволу; інакше null.
        AbsenceFreshnessDto? absences = null;
        if (await sections.AbsencesAvailable(ct))
        {
            var absenceSource = await resolver.Source(area, CabinetSections.AbsencePermission, ct);
            absences = (await sections.AbsenceFreshness(absenceSource.Ids, ct)).Dto;
        }
        var roots = area.Roots.Select(r => new RootDepartmentDto(r.Id, r.Name)).ToList();
        var flags = new SectionFlagsDto(
            await sections.VacanciesAvailable(ct), await sections.NewcomersAvailable(ct), user.Has(ManagerCabinetModule.TeamRead),
            await toggles.IsEnabled(ManagerCabinetModule.TurnoverFeature.Key, ct), await sections.AbsencesAvailable(ct),
            await toggles.IsEnabled(ManagerCabinetModule.RisksFeature.Key, ct));
        return new ScopeDto(roots, roots.Count == 1 ? roots[0].Id : null, new DataFreshnessDto(new FreshnessDto(freshness.ImportedAt), absences), flags,
            area.Configured, area.Configured ? null : ManagerCabinetSettings.EmptyScopeMessage);
    }
}

// ---- Плитки ----

public sealed record GetSummaryQuery(Guid? DepartmentId) : IQuery<SummaryDto>;

internal sealed class GetSummaryHandler(
    CabinetAreaResolver resolver, CabinetSections sections, IOrgOverview org, IRecruitingOverview recruiting, IAbsenceOverview absences,
    ISettings settings, IFeatureToggles toggles, ILearningOverview learning, TimeProvider time) : IQueryHandler<GetSummaryQuery, SummaryDto>
{
    public async Task<SummaryDto> Handle(GetSummaryQuery query, CancellationToken ct)
    {
        var area = await resolver.Resolve(query.DepartmentId, ct);
        var today = KyivTime.Today(time);
        var freshness = await org.GetDataFreshness(area.Selected.ToList(), OrgDataset.Structure, ct);
        var freshnessDto = new FreshnessDto(freshness.ImportedAt);
        if (!area.Configured)
            return new SummaryDto(today, query.DepartmentId, new DataFreshnessDto(freshnessDto, null), false, ManagerCabinetSettings.EmptyScopeMessage, null, null, null, null, null);

        // Активні трудові відносини читаємо один раз: укомплектованість, чисельність і стаж — з одного знімка.
        var snapshot = await org.GetSnapshot(area.Selected, today, ct);
        var planned = snapshot.Staffing.Sum(r => r.PlannedRate);
        var filled = snapshot.Staffing.Sum(r => r.FilledFte);
        var people = snapshot.Headcount;
        var tenure = snapshot.Tenure;

        var vacancyTile = await VacancyTile(area, planned, filled, today, ct);
        var newcomers = await sections.Newcomers(area, false, ct);
        var turnover = await toggles.IsEnabled(ManagerCabinetModule.TurnoverFeature.Key, ct) ? await TurnoverTile(area, today, ct) : null;

        var (presence, absenceFreshness) = await PresenceTile(area, today, ct);
        return new SummaryDto(today, query.DepartmentId, new DataFreshnessDto(freshnessDto, absenceFreshness), true, null,
            new StaffingTileDto(planned, filled, CabinetMetrics.Deviation(planned, filled), CabinetMetrics.FillPercent(planned, filled), people),
            new TenureTileDto(tenure.CompanyYears, tenure.PositionYears), vacancyTile,
            newcomers is null ? null : new NewcomerTileDto(newcomers.Count, newcomers.Count(n => n.TasksOverdue > 0 || n.MissedCheckpoints > 0)),
            turnover, presence, await LearningTile(area, ct));
    }

    /// <summary>«Навчання команди»: лише з <c>development.team.read</c> і тоглом <c>development</c>; підрозділ поза областю — <c>null</c> (як інші плитки).</summary>
    private async Task<LearningTileDto?> LearningTile(CabinetArea area, CancellationToken ct)
    {
        if (!await toggles.IsEnabled(DevelopmentFeatureKeys.Module, ct)) return null;
        var source = await resolver.Source(area, DevelopmentPermissionCodes.TeamRead, ct);
        if (!source.VisibleFor(area, false)) return null;
        var s = await learning.GetTeamSummary(source.Ids.ToList(), ct);
        return new LearningTileDto(s.Employees, s.Assigned, s.InProgress, s.Completed, s.Overdue, s.MandatoryCompletionPercent);
    }

    /// <summary>
    /// «Стан працівників»: лише з <c>manager.absence.read</c>, увімкненим тоглом і хоч одним імпортом відсутностей (інакше плитка <c>null</c>:
    /// порожній стан, а не нулі). Область — перетин області кабінету й дозволу; підрозділ поза нею — <c>null</c>, не 404 (як інші плитки).
    /// Рахується лише за підрозділами, чиє джерело має імпорт відсутностей; решта — <c>partial</c> із кількостями охоплення.
    /// Друге значення — давність відсутностей для <c>dataFreshness.absences</c> (<c>null</c> без права чи тоглу).
    /// </summary>
    private async Task<(PresenceTileDto? Tile, AbsenceFreshnessDto? Freshness)> PresenceTile(CabinetArea area, DateOnly today, CancellationToken ct)
    {
        if (!await sections.AbsencesAvailable(ct)) return (null, null);
        var source = await resolver.Source(area, CabinetSections.AbsencePermission, ct);
        if (!source.VisibleFor(area, false)) return (null, null);
        var (freshness, covered) = await sections.AbsenceFreshness(source.Ids, ct);
        if (!freshness.HasAnyImport) return (null, freshness);

        var warnDays = CabinetMetrics.InRange(
            await settings.Get(ManagerCabinetSettings.VacationBalanceWarnDays, ManagerCabinetSettings.DefaultVacationBalanceWarnDays, ct),
            1, 366, ManagerCabinetSettings.DefaultVacationBalanceWarnDays);
        var stats = await absences.GetPresence(covered, today, ct);
        var balance = await absences.CountBalanceAbove(covered, warnDays, today, ct);
        var k = stats.ByKind;
        return (new PresenceTileDto(today, stats.Headcount, stats.Working, stats.Absent,
            new PresenceKindsDto(k.Annual, k.Unpaid, k.Sick, k.Maternity, k.Other),
            new BalanceWarnDto(balance.AsOf is null ? null : balance.People, balance.AsOf, warnDays), freshness,
            freshness.Partial, freshness.CoveredDepartments, freshness.TotalDepartments), freshness);
    }

    private async Task<VacancyTileDto?> VacancyTile(CabinetArea area, decimal planned, decimal filled, DateOnly today, CancellationToken ct)
    {
        var section = await sections.Vacancies(area, false, false, ct);
        if (section is null) return null;
        var vacancies = section.Items;
        var source = section.Source;
        var thresholds = await recruiting.VacancyAgeThresholds(ct);
        var ages = vacancies.Select(v => CabinetMetrics.AgeDays(today, v.OpenedAt)).ToList();
        var ratesToClose = CabinetMetrics.RatesToClose(vacancies.Select(v => (v.Openings, v.Hired)));

        var months = CabinetMetrics.InRange(await settings.Get(ManagerCabinetSettings.ClosingMonths, ManagerCabinetSettings.DefaultClosingMonths, ct),
            1, 120, ManagerCabinetSettings.DefaultClosingMonths);
        var stats = source.Ids.Count == 0
            ? new VacancyStats(0, null)
            : await recruiting.GetVacancyStats(source.Ids, KyivTime.StartOf(today.AddMonths(-months)), time.GetUtcNow(), ct);
        // Штат — за областю кабінету, вакансії — за областю recruiting.vacancy.read: «непокриті» лише коли це та сама область.
        var sameScope = source.Ids.SetEquals(area.Selected);
        return new VacancyTileDto(vacancies.Count, ratesToClose, CabinetMetrics.UncoveredVacantRates(planned, filled, ratesToClose, sameScope),
            CabinetMetrics.Average(ages), CabinetMetrics.OlderThan(ages, thresholds).Select(b => new AgeBucketDto(b.Days, b.Count)).ToList(),
            stats.Closed, stats.AverageClosingDays, months);
    }

    private async Task<TurnoverTileDto> TurnoverTile(CabinetArea area, DateOnly today, CancellationToken ct)
    {
        var months = CabinetMetrics.InRange(await settings.Get(ManagerCabinetSettings.TurnoverMonths, ManagerCabinetSettings.DefaultTurnoverMonths, ct),
            1, 120, ManagerCabinetSettings.DefaultTurnoverMonths);
        // Поріг ранньої плинності визначає й вікно когорти: значення поза межами Org — як відсутнє (за замовчуванням).
        var early = CabinetMetrics.InRange(await settings.Get(ManagerCabinetSettings.EarlyLeaveDays, ManagerCabinetSettings.DefaultEarlyLeaveDays, ct),
            TurnoverLimits.MinEarlyLeaveDays, TurnoverLimits.MaxEarlyLeaveDays, ManagerCabinetSettings.DefaultEarlyLeaveDays);
        // Період (D − N міс, D]: рівно N кінців місяців, з яких береться середньооблікова.
        var stats = await org.GetTurnover(area.Selected, today.AddMonths(-months).AddDays(1), today, early, ct);
        return new TurnoverTileDto(stats.TurnoverPercent, stats.Left, stats.AverageHeadcount, stats.EarlyTurnoverPercent, stats.EarlyCohort,
            stats.EarlyLeft, months, early);
    }
}

// ---- Укомплектованість за підрозділами ----

public sealed record GetStaffingQuery(Guid? DepartmentId) : IQuery<StaffingDto>;

internal sealed class GetStaffingHandler(CabinetAreaResolver resolver, IOrgOverview org, ISettings settings, TimeProvider time)
    : IQueryHandler<GetStaffingQuery, StaffingDto>
{
    public async Task<StaffingDto> Handle(GetStaffingQuery query, CancellationToken ct)
    {
        var area = await resolver.Resolve(query.DepartmentId, ct);
        var today = KyivTime.Today(time);
        var threshold = await settings.Get(ManagerCabinetSettings.UnderstaffedThresholdPct, ManagerCabinetSettings.DefaultUnderstaffedThresholdPct, ct);
        if (!area.Configured) return new StaffingDto(today, threshold, []);

        var rows = (await org.GetStaffing(area.Selected, today, ct)).ToLookup(r => r.DepartmentId);
        var nodes = area.Tree.Where(d => area.Selected.Contains(d.Id)).ToList();
        var result = new List<DepartmentStaffingDto>();
        foreach (var node in nodes)
        {
            var own = rows[node.Id].ToList();
            var planned = own.Sum(r => r.PlannedRate);
            var filled = own.Sum(r => r.FilledFte);
            var subtree = nodes.Where(n => n.Path.StartsWith(node.Path, StringComparison.Ordinal)).SelectMany(n => rows[n.Id]).ToList();
            var subPlanned = subtree.Sum(r => r.PlannedRate);
            var subFilled = subtree.Sum(r => r.FilledFte);
            var subPercent = CabinetMetrics.FillPercent(subPlanned, subFilled);
            result.Add(new DepartmentStaffingDto(node.Id, node.ParentId is { } p && area.Selected.Contains(p) ? p : null, node.Name,
                planned, filled, CabinetMetrics.Deviation(planned, filled), CabinetMetrics.FillPercent(planned, filled),
                subPlanned, subFilled, subPercent, CabinetMetrics.BelowThreshold(subPercent, threshold),
                own.Select(r => new PositionStaffingDto(r.PositionId, r.PositionName, r.PlannedRate, r.FilledFte,
                    CabinetMetrics.Deviation(r.PlannedRate, r.FilledFte), CabinetMetrics.FillPercent(r.PlannedRate, r.FilledFte), r.People)).ToList()));
        }
        return new StaffingDto(today, threshold, result);
    }
}

// ---- Команда ----

public sealed record GetTeamQuery(Guid? DepartmentId, string? Search, string? Cursor) : IQuery<TeamDto>;

/// <summary>
/// Поіменний склад: область — перетин області кабінету з областю <c>manager.team.read</c> (ПІБ бачить лише той, хто має їх у своїй
/// області). Курсор для клієнта непрозорий: ключ сортування Org (з ПІБ) захищено Data Protection, прив'язано до користувача й
/// обмежено в часі; підроблений чи чужий курсор — 400.
/// </summary>
internal sealed class GetTeamHandler(
    CabinetAreaResolver resolver, CabinetSections sections, IOrgOverview org, ICurrentUser user, IServiceProvider services, TimeProvider time)
    : IQueryHandler<GetTeamQuery, TeamDto>
{
    private const int PageSize = 50;
    private const string CursorPurpose = "manager-cabinet.team-cursor";
    private static readonly TimeSpan CursorLifetime = TimeSpan.FromHours(1);

    public async Task<TeamDto> Handle(GetTeamQuery query, CancellationToken ct)
    {
        var area = await resolver.Resolve(query.DepartmentId, ct);
        var source = await resolver.Source(area, ManagerCabinetModule.TeamRead, ct);
        CabinetAreaResolver.EnsureVisible(area, source);
        var today = KyivTime.Today(time);
        var orgCursor = string.IsNullOrEmpty(query.Cursor) ? null : Unprotect(query.Cursor);
        if (source.Ids.Count == 0) return new TeamDto([], [], null, []);

        var departments = area.Tree.Where(d => source.Ids.Contains(d.Id))
            .Select(d => new TeamDepartmentDto(d.Id, d.ParentId is { } p && source.Ids.Contains(p) ? p : null, d.Name, d.HeadName)).ToList();
        var page = await org.ListEmployees(source.Ids, today, query.Search, orgCursor, PageSize, ct);

        // «На адаптації»: лише особи сторінки й лише id (без планів і задач справ); область — як у секції «Новачки».
        var onAdaptation = await sections.AdaptationPersonIds(area, page.Items.Select(e => e.PersonId).ToList(), ct);

        // «Зараз відсутній до …»: лише з manager.absence.read й лише для людей підрозділів в області цього дозволу.
        var marks = await sections.AbsenceMarks(area, page.Items, today, ct);

        var people = page.Items.Select(e => new ManagerTeamMemberDto(e.PersonId, e.FullName, e.DepartmentId, e.DepartmentName, e.PositionName, e.StartDate,
            CabinetMetrics.Years(e.CompanyStartDate, today), onAdaptation.Contains(e.PersonId), marks.GetValueOrDefault(e.PersonId))).ToList();

        // Вакантні ставки (план − факт) віддаємо разом із першою сторінкою.
        IReadOnlyList<VacantSlotDto> vacant = [];
        if (orgCursor is null)
            vacant = (await org.GetStaffing(source.Ids, today, ct))
                .Where(r => r.PlannedRate - r.FilledFte > 0)
                .Select(r => new VacantSlotDto(r.DepartmentId, r.DepartmentName, r.PositionId, r.PositionName, r.PlannedRate - r.FilledFte)).ToList();
        return new TeamDto(departments, people, page.NextCursor is { } next ? Protect(next) : null, vacant);
    }

    private ITimeLimitedDataProtector Protector() =>
        services.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector(CursorPurpose, (user.UserId ?? Guid.Empty).ToString("N")).ToTimeLimitedDataProtector();

    private string Protect(string orgCursor) => Protector().Protect(orgCursor, CursorLifetime);

    private string Unprotect(string cursor)
    {
        try { return Protector().Unprotect(cursor); }
        catch (CryptographicException) { throw new AppException("invalid_cursor", "Некоректний курсор сторінки.", StatusCodes.Status400BadRequest); }
    }
}

// ---- Вакансії й новачки ----

public sealed record GetVacanciesQuery(Guid? DepartmentId, bool Mine) : IQuery<VacanciesDto>;

internal sealed class GetVacanciesHandler(
    CabinetAreaResolver resolver, CabinetSections sections, IRecruitingOverview recruiting, ICurrentUser user, TimeProvider time)
    : IQueryHandler<GetVacanciesQuery, VacanciesDto>
{
    public async Task<VacanciesDto> Handle(GetVacanciesQuery query, CancellationToken ct)
    {
        var area = await resolver.Resolve(query.DepartmentId, ct);
        var vacancies = (await sections.Vacancies(area, query.Mine, true, ct))?.Items ?? [];
        var today = KyivTime.Today(time);
        var me = user.UserId;
        var rows = vacancies.Select(v => new VacancyRowDto(v.VacancyId, v.Title, v.DepartmentId, v.DepartmentName, v.Openings, v.Hired, v.OpenedAt,
                CabinetMetrics.AgeDays(today, v.OpenedAt), (me is not null && v.RequisitionCreatedBy == me) || (user.EmployeeId is { } person && v.ManagerPersonId == person),
                v.Stages.Select(s => new FunnelStageDto(s.Code, s.Name, s.SortOrder, s.Count)).ToList(), v.Applications, v.Finalists, v.SlaOverdue))
            .OrderByDescending(v => v.AgeDays).ThenBy(v => v.VacancyId).ToList();
        return new VacanciesDto(await recruiting.VacancyAgeThresholds(ct), rows);
    }
}

public sealed record GetNewcomersQuery(Guid? DepartmentId) : IQuery<NewcomersDto>;

internal sealed class GetNewcomersHandler(CabinetAreaResolver resolver, CabinetSections sections, IAccessDirectory access)
    : IQueryHandler<GetNewcomersQuery, NewcomersDto>
{
    public async Task<NewcomersDto> Handle(GetNewcomersQuery query, CancellationToken ct)
    {
        var area = await resolver.Resolve(query.DepartmentId, ct);
        var cases = await sections.Newcomers(area, true, ct) ?? [];
        var mentorIds = cases.Where(c => c.MentorUserId is not null).Select(c => c.MentorUserId!.Value).Distinct().ToList();
        var names = mentorIds.Count == 0 ? [] : (await access.GetUsers(mentorIds, ct)).ToDictionary(u => u.UserId, u => u.Name);
        return new NewcomersDto(cases.Select(c => new NewcomerRowDto(c.CaseId, c.NewcomerName, c.PositionName, c.DepartmentId, c.DepartmentName,
            c.Status, c.StartDate, c.ProbationEndDate, c.MentorUserId is { } m ? names.GetValueOrDefault(m) : null, c.TasksDone, c.TasksTotal,
            c.TasksOverdue, c.NextCheckpointDay, c.NextCheckpointDue, c.MissedCheckpoints, c.DecisionDue,
            c.TasksOverdue > 0 || c.MissedCheckpoints > 0)).ToList());
    }
}

// ---- Вхідні дії ----

public sealed record GetInboxQuery(string? Module) : IQuery<InboxDto>;

internal sealed class GetInboxHandler(IEnumerable<IPendingActionSource> sources, ISettings settings)
    : IQueryHandler<GetInboxQuery, InboxDto>
{
    public async Task<InboxDto> Handle(GetInboxQuery query, CancellationToken ct)
    {
        var max = Math.Clamp(await settings.Get(ManagerCabinetSettings.InboxMaxPerSource, ManagerCabinetSettings.DefaultInboxMaxPerSource, ct), 1, 1000);
        var pages = new List<(string Module, PendingActionPage Page)>();
        foreach (var source in sources) pages.Add((source.Module, await source.ForCurrentUser(max, ct)));

        var ordered = InboxOrder.Sort(pages.SelectMany(p => p.Page.Items));
        var items = string.IsNullOrWhiteSpace(query.Module)
            ? ordered
            : ordered.Where(a => string.Equals(a.Module, query.Module.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        // Кількості — справжні (COUNT у джерелах), а не довжина обрізаного списку.
        return new InboxDto(pages.Sum(p => p.Page.Total), pages.Sum(p => p.Page.OverdueTotal), pages.Any(p => p.Page.Truncated),
            pages.GroupBy(p => p.Module).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => new InboxModuleDto(g.Key, g.Sum(p => p.Page.Total)))
                .Where(m => m.Count > 0).ToList(),
            items.Select(a => new InboxItemDto(a.Key, a.Module, a.Kind, a.Title, a.Subject, a.DepartmentName, a.DueOn, a.Overdue, a.Link)).ToList());
    }
}

public static class InboxOrder
{
    /// <summary>Спершу прострочені, далі за строком (без строку — в кінці), для рівних — за ключем (стабільний порядок).</summary>
    public static IReadOnlyList<PendingAction> Sort(IEnumerable<PendingAction> actions) => PendingActionOrder.Sort(actions);
}
