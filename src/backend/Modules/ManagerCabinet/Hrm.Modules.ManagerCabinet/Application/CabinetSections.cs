using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Features;
using Hrm.Platform.Security;

namespace Hrm.Modules.ManagerCabinet.Application;

/// <summary>Відкриті вакансії секції разом з областю, з якої їх узято (<see cref="Source"/>): метрики, що порівнюють їх зі штатом, мусять брати ту саму область.</summary>
internal sealed record VacancySection(IReadOnlyList<VacancyOverview> Items, SourceScope Source);

/// <summary>
/// Дані секцій кабінету з модулів-джерел. Область секції — перетин області кабінету з областю дозволу-джерела; вимкнений
/// тогл модуля-джерела так само, як відсутній дозвіл, дає <c>null</c> (UI розділ не показує).
/// </summary>
internal sealed class CabinetSections(
    CabinetAreaResolver resolver, ICurrentUser user, IFeatureToggles toggles, IRecruitingOverview recruiting, IOnboardingOverview onboarding,
    IAbsenceOverview absences, ILearningOverview learning, ISettings settings, TimeProvider time)
{
    public const string VacancyPermission = "recruiting.vacancy.read";
    public const string CasePermission = "onboarding.case.read";
    public const string AbsencePermission = ManagerCabinetModule.AbsenceRead;

    /// <summary>Секції відсутностей: дозвіл <c>manager.absence.read</c> і тогл <c>manager-cabinet.absences</c> (поверх тоглу кабінету).</summary>
    public async Task<bool> AbsencesAvailable(CancellationToken ct) =>
        user.Has(AbsencePermission) && await toggles.IsEnabled(ManagerCabinetModule.AbsencesFeature.Key, ct);

    /// <summary>
    /// Давність і охоплення відсутностей області за джерелами підрозділів: <c>Stale</c> — старші за налаштований поріг (48 год) чи давність
    /// невідома; <c>CoveredIds</c> — підрозділи, для яких є імпорт (метрики відсутностей рахуються лише за ними).
    /// </summary>
    public async Task<(AbsenceFreshnessDto Dto, IReadOnlyList<Guid> CoveredIds)> AbsenceFreshness(IReadOnlyCollection<Guid> departmentIds, CancellationToken ct)
    {
        var coverage = await absences.GetCoverage(departmentIds, ct);
        var hours = CabinetMetrics.InRange(await settings.Get(ManagerCabinetSettings.AbsenceStaleHours, ManagerCabinetSettings.DefaultAbsenceStaleHours, ct),
            1, 24 * 365, ManagerCabinetSettings.DefaultAbsenceStaleHours);
        var stale = coverage.HasAnyImport && (coverage.ImportedAt is not { } at || time.GetUtcNow() - at > TimeSpan.FromHours(hours));
        return (new AbsenceFreshnessDto(coverage.ImportedAt, coverage.HasAnyImport, stale, coverage.HasAnyImport && coverage.Partial,
            coverage.CoveredDepartmentIds.Count, coverage.TotalDepartments), coverage.CoveredDepartmentIds);
    }

    /// <summary>
    /// Позначки «зараз відсутній» для людей сторінки «Команди»: лише підтверджені відсутності й лише для людей підрозділів в області
    /// <c>manager.absence.read</c> (перетин із областю кабінету). Без дозволу чи при вимкненому тоглі — порожньо.
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, TeamAbsenceMarkDto>> AbsenceMarks(
        CabinetArea area, IReadOnlyCollection<EmployeeRow> people, DateOnly today, CancellationToken ct)
    {
        if (people.Count == 0 || !await AbsencesAvailable(ct)) return new Dictionary<Guid, TeamAbsenceMarkDto>();
        var source = await resolver.Source(area, AbsencePermission, ct);
        if (source.Ids.Count == 0) return new Dictionary<Guid, TeamAbsenceMarkDto>();
        var visible = people.Where(p => source.Ids.Contains(p.DepartmentId)).Select(p => p.PersonId).Distinct().ToList();
        return (await absences.CurrentAbsences(visible, source.Ids, today, ct)).ToDictionary(a => a.PersonId, a => new TeamAbsenceMarkDto(a.Kind, a.Until));
    }

    public async Task<bool> VacanciesAvailable(CancellationToken ct) =>
        user.Has(VacancyPermission) && await toggles.IsEnabled(RecruitingFeatureKeys.Requisitions, ct);

    public async Task<bool> NewcomersAvailable(CancellationToken ct) =>
        user.Has(CasePermission) && await toggles.IsEnabled(OnboardingFeatureKeys.Module, ct);

    /// <summary>
    /// Відкриті вакансії області. <paramref name="strict"/> — ендпоінт: підрозділ поза областю секції дає 404; інакше (плитки) секція
    /// просто <c>null</c>.
    /// </summary>
    public async Task<VacancySection?> Vacancies(CabinetArea area, bool mine, bool strict, CancellationToken ct)
    {
        if (!await VacanciesAvailable(ct)) return strict ? throw CabinetAreaResolver.DepartmentNotFound() : null;
        var source = await resolver.Source(area, VacancyPermission, ct);
        if (!source.VisibleFor(area, false))
            return strict ? throw CabinetAreaResolver.DepartmentNotFound() : null;
        if (source.Ids.Count == 0) return new VacancySection([], source);
        return new VacancySection(await recruiting.ListVacancies(source.Ids, mine ? user.UserId : null, mine ? user.EmployeeId : null, ct), source);
    }

    /// <summary>
    /// Особи Org, що зараз на адаптації, серед <paramref name="personIds"/> (позначка в «Команді»): лише id, без планів і задач справ.
    /// Область — та сама, що й у <see cref="Newcomers"/>.
    /// </summary>
    public async Task<IReadOnlySet<Guid>> AdaptationPersonIds(CabinetArea area, IReadOnlyCollection<Guid> personIds, CancellationToken ct)
    {
        var result = new HashSet<Guid>();
        if (personIds.Count == 0 || !await NewcomersAvailable(ct)) return result;
        var source = await resolver.Source(area, CasePermission, ct);
        if (!source.VisibleFor(area, true)) return result;
        if (source.Ids.Count > 0) result.UnionWith(await onboarding.ListAdaptationPersonIds(source.Ids, null, personIds, ct));
        if (source.Own && !source.Unrestricted && user.UserId is { } me && area.Selected.Count > 0)
            result.UnionWith(await onboarding.ListAdaptationPersonIds(area.Selected, me, personIds, ct));
        return result;
    }

    /// <summary>
    /// Новачки на адаптації. Для області <c>own</c> — лише справи, де поточний користувач керівник; для підрозділів — усі справи
    /// перетину. Результат об'єднується без дублів.
    /// </summary>
    public async Task<IReadOnlyList<NewcomerOverview>?> Newcomers(CabinetArea area, bool strict, CancellationToken ct)
    {
        if (!await NewcomersAvailable(ct)) return strict ? throw CabinetAreaResolver.DepartmentNotFound() : null;
        var source = await resolver.Source(area, CasePermission, ct);
        if (!source.VisibleFor(area, true))
            return strict ? throw CabinetAreaResolver.DepartmentNotFound() : null;

        var cases = new Dictionary<Guid, NewcomerOverview>();
        if (source.Ids.Count > 0)
            foreach (var c in await onboarding.ListActiveCases(source.Ids, null, ct)) cases[c.CaseId] = c;
        if (source.Own && !source.Unrestricted && user.UserId is { } me && area.Selected.Count > 0)
            foreach (var c in await onboarding.ListActiveCases(area.Selected, me, ct)) cases[c.CaseId] = c;
        return cases.Values.OrderBy(c => c.StartDate is null).ThenBy(c => c.StartDate).ThenBy(c => c.CaseId).ToList();
    }

    /// <summary>
    /// Справи звільнення з останнім днем у горизонті «Найближчих строків»: лише факт і дата (без категорії, причин, рекомендацій і анкет). Область —
    /// перетин області кабінету з <c>offboarding.case.read</c>; для <c>own</c> — справи, де поточний користувач керівник. Вимкнений процес
    /// звільнення чи модуль дають порожній результат.
    /// </summary>
    public async Task<IReadOnlyList<UpcomingExit>> UpcomingExits(CabinetArea area, DateOnly from, DateOnly to, CancellationToken ct)
    {
        if (!user.Has(OffboardingPermissionCodes.CaseRead) || !await toggles.IsEnabled(OnboardingFeatureKeys.Module, ct)
            || !await toggles.IsEnabled(OnboardingFeatureKeys.Offboarding, ct)) return [];
        var source = await resolver.Source(area, OffboardingPermissionCodes.CaseRead, ct);
        if (!source.VisibleFor(area, true)) return [];
        var exits = new Dictionary<Guid, UpcomingExit>();
        if (source.Ids.Count > 0)
            foreach (var e in await onboarding.ListUpcomingExits(source.Ids, null, from, to, ct)) exits[e.CaseId] = e;
        if (source.Own && !source.Unrestricted && user.UserId is { } me && area.Selected.Count > 0)
            foreach (var e in await onboarding.ListUpcomingExits(area.Selected, me, from, to, ct)) exits[e.CaseId] = e;
        return exits.Values.OrderBy(e => e.LastDay).ThenBy(e => e.CaseId).ToList();
    }

    /// <summary>«Навчання команди»: лише з <c>development.team.read</c> і тоглом <c>development</c>; підрозділ поза областю — <c>null</c> (як інші плитки).</summary>
    public async Task<LearningTileDto?> Learning(CabinetArea area, CancellationToken ct)
    {
        if (!await toggles.IsEnabled(DevelopmentFeatureKeys.Module, ct)) return null;
        var source = await resolver.Source(area, DevelopmentPermissionCodes.TeamRead, ct);
        if (!source.VisibleFor(area, false)) return null;
        var s = await learning.GetTeamSummary(source.Ids.ToList(), ct);
        return new LearningTileDto(s.Employees, s.Assigned, s.InProgress, s.Completed, s.Overdue, s.MandatoryCompletionPercent);
    }
}
