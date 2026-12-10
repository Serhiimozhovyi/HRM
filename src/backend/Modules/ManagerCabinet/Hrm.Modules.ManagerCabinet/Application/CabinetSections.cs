using Hrm.Modules.Onboarding.Contracts;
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
    CabinetAreaResolver resolver, ICurrentUser user, IFeatureToggles toggles, IRecruitingOverview recruiting, IOnboardingOverview onboarding)
{
    public const string VacancyPermission = "recruiting.vacancy.read";
    public const string CasePermission = "onboarding.case.read";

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
        return new VacancySection(await recruiting.ListVacancies(source.Ids, mine ? user.UserId : null, ct), source);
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
}
