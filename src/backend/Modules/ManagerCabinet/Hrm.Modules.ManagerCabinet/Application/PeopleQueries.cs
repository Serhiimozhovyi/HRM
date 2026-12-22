using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Analytics;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;

namespace Hrm.Modules.ManagerCabinet.Application;

/// <summary>
/// Частка прийнятих, хто пішов не пізніше <see cref="Days"/> днів від прийому; лише прийняті, для яких цей строк уже минув. <see cref="State"/>: <c>shown</c>, <c>hidden</c> (прийнятих менше за поріг),
/// <c>no_data</c> (у вікні нікого не прийнято). Числа — лише для <c>shown</c>.
/// </summary>
public sealed record ManagerEarlyLeaveDto(int Days, string State, decimal? Percent, int? Left, int? Hired);

/// <summary>
/// Адаптація: <see cref="Early"/> порожнє з вимкненим тоглом плинності (Q-53); <see cref="Active"/> — новачки зараз, з них прострочені, без наставника й ті,
/// по кому настав час рішення (порожньо без <c>onboarding.case.read</c>).
/// </summary>
public sealed record ManagerAdaptationDto(IReadOnlyList<ManagerEarlyLeaveDto>? Early, int? Active, int? Overdue, int? WithoutMentor, int? DecisionDue);

/// <summary>Ключова посада й готовність наступників: лише кількості, імена — в картці резерву за її правами.</summary>
public sealed record ManagerKeyPositionDto(
    Guid KeyPositionId, string PositionName, string DepartmentName, int Successors, int ReadyNow, int InOneYear, int Later);

public sealed record ManagerSuccessionDto(int KeyPositions, int Covered, int ReadyNow, IReadOnlyList<ManagerKeyPositionDto> Items);

/// <summary>Блоки БВ-8. Блок без дозволу-джерела чи з вимкненим модулем — <c>null</c>.</summary>
public sealed record ManagerPeopleDto(
    DateOnly AsOf, int MinGroup, ManagerAdaptationDto? Adaptation, ManagerSuccessionDto? Succession, LearningTileDto? Learning);

public sealed record GetPeopleQuery(Guid? DepartmentId) : IQuery<ManagerPeopleDto>;

/// <summary>
/// «Розвиток підрозділу» (БВ-8): адаптація, наступники, навчання. Області — перетин області кабінету з дозволом джерела; видимість наступників перевіряє
/// Development (ніхто не бачить посади, яку обіймає чи куди номінований сам).
/// </summary>
internal sealed class GetPeopleHandler(
    CabinetAreaResolver resolver, CabinetSections sections, IOrgOverview org, IReserveOverview reserve, ISettings settings, IFeatureToggles toggles,
    TimeProvider time) : IQueryHandler<GetPeopleQuery, ManagerPeopleDto>
{
    private const string Shown = "shown";
    private const string Hidden = "hidden";
    private const string NoData = "no_data";

    public async Task<ManagerPeopleDto> Handle(GetPeopleQuery query, CancellationToken ct)
    {
        var area = await resolver.Resolve(query.DepartmentId, ct);
        var today = KyivTime.Today(time);
        var min = await AnalyticsSettings.ReadMinGroup(settings, ct);
        if (!area.Configured) return new ManagerPeopleDto(today, min, null, null, null);

        var early = await Early(area, today, min, ct);
        var newcomers = await sections.Newcomers(area, false, ct);
        var adaptation = early is null && newcomers is null ? null : new ManagerAdaptationDto(early, newcomers?.Count,
            newcomers?.Count(n => n.TasksOverdue > 0 || n.MissedCheckpoints > 0), newcomers?.Count(n => n.MentorUserId is null), newcomers?.Count(n => n.DecisionDue));

        var succession = await reserve.ForCurrentUser(area.Selected, ct);
        return new ManagerPeopleDto(today, min, adaptation,
            succession is null ? null : new ManagerSuccessionDto(succession.KeyPositions, succession.Covered, succession.ReadyNow,
                succession.Items.Select(i => new ManagerKeyPositionDto(i.KeyPositionId, i.PositionName, i.DepartmentName, i.Successors, i.ReadyNow, i.InOneYear, i.Later)).ToList()),
            await sections.Learning(area, ct));
    }

    private async Task<IReadOnlyList<ManagerEarlyLeaveDto>?> Early(CabinetArea area, DateOnly today, int min, CancellationToken ct)
    {
        if (!await toggles.IsEnabled(ManagerCabinetModule.TurnoverFeature.Key, ct)) return null;
        var result = new List<ManagerEarlyLeaveDto>();
        foreach (var (key, fallback) in new[]
                 {
                     (ManagerCabinetSettings.EarlyLeaveDaysShort, ManagerCabinetSettings.DefaultEarlyLeaveDaysShort),
                     (ManagerCabinetSettings.EarlyLeaveDays, ManagerCabinetSettings.DefaultEarlyLeaveDays)
                 })
        {
            var days = CabinetMetrics.InRange(await settings.Get(key, fallback, ct), TurnoverLimits.MinEarlyLeaveDays, TurnoverLimits.MaxEarlyLeaveDays, fallback);
            var s = await org.GetTurnover(area.Selected, today.AddYears(-1).AddDays(1), today, days, ct);
            result.Add(s.EarlyCohort == 0 ? new ManagerEarlyLeaveDto(days, NoData, null, null, null)
                : SmallCellSuppression.Suppressed(s.EarlyCohort, min) ? new ManagerEarlyLeaveDto(days, Hidden, null, null, null)
                : new ManagerEarlyLeaveDto(days, Shown, s.EarlyTurnoverPercent, s.EarlyLeft, s.EarlyCohort));
        }
        return result;
    }
}
