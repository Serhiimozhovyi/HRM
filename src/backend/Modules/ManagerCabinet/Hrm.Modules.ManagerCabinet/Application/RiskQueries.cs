using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Reports.Contracts;
using Hrm.Platform.Analytics;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;

namespace Hrm.Modules.ManagerCabinet.Application;

/// <summary>
/// Ознака ризику: <see cref="Value"/> — показник (відсоток чи місяці), <see cref="Threshold"/> — поріг, <see cref="Count"/> з <see cref="Of"/> — числа за ним.
/// Для прихованих і відсутніх даних усі числа порожні.
/// </summary>
public sealed record RiskSignalDto(string Code, string State, decimal? Value, decimal Threshold, decimal? Count, decimal? Of);

public sealed record RiskDto(string Kind, string State, IReadOnlyList<RiskSignalDto> Signals);

/// <summary>Підрозділ: власні ставки й працівники, без підпорядкованих. Вакансії порожні без дозволу на них.</summary>
public sealed record DepartmentRisksDto(
    Guid DepartmentId, string Name, string? ParentName, decimal PlannedRate, decimal FilledFte, decimal? FillPercent, int? OpenVacancies, int? OldVacancies,
    IReadOnlyList<RiskDto> Risks);

/// <summary>Що не враховано чи враховано неповно; <see cref="Value"/> — число до примітки (місяців, підрозділів).</summary>
public sealed record RiskNoteDto(string Code, int? Value);

public sealed record RisksDto(
    DateOnly AsOf, DateOnly? MetricsMonth, bool ScopeConfigured, string? EmptyStateMessage, RiskThresholdsDto Thresholds, int OldVacancyDays,
    IReadOnlyList<RiskNoteDto> Notes, IReadOnlyList<DepartmentRisksDto> Departments, int DepartmentsTotal, bool Truncated);

public static class RiskNotes
{
    public const string OvertimeMissing = "overtime_missing";

    /// <summary>За який місяць табель; значення — РРРРММ.</summary>
    public const string OvertimeMonth = "overtime_month";
    public const string MetricsUnavailable = "metrics_unavailable";
    public const string MetricsMissing = "metrics_missing";
    public const string HistoryShort = "history_short";
    public const string HistoryApproximate = "history_approximate";
    public const string NoExits = "no_exits";
    public const string AbsencesUnavailable = "absences_unavailable";
    public const string AbsencesMissing = "absences_missing";
    public const string AbsencesPartial = "absences_partial";
    public const string BalancesMissing = "balances_missing";
}

public sealed record GetRisksQuery(Guid? DepartmentId) : IQuery<RisksDto>;

/// <summary>
/// HR-ризики підрозділів (БВ-7). Кожне джерело — в перетині області кабінету з областю свого дозволу: плинність і недоукомплектування —
/// <c>reports.metrics.read</c>, відпустки й лікарняні — <c>manager.absence.read</c>. Рахуються лише власні працівники підрозділу: рядки не перетинаються, тож
/// приховане в одному не обчислюється з інших. Імен і id людей у відповіді немає.
/// </summary>
internal sealed class GetRisksHandler(
    CabinetAreaResolver resolver, CabinetSections sections, IOrgOverview org, IAbsenceOverview absences, IOvertimeFacts overtime, IDepartmentTrendReader trends, ISettings settings,
    TimeProvider time) : IQueryHandler<GetRisksQuery, RisksDto>
{
    private const int MaxDepartments = 300;
    private const int OldVacancyDays = 60;

    public async Task<RisksDto> Handle(GetRisksQuery query, CancellationToken ct)
    {
        var area = await resolver.Resolve(query.DepartmentId, ct);
        var today = KyivTime.Today(time);
        var t = await Thresholds(ct);
        if (!area.Configured) return new RisksDto(today, null, false, ManagerCabinetSettings.EmptyScopeMessage, t, OldVacancyDays, [], [], 0, false);

        var notes = new List<RiskNoteDto>();
        var staffing = (await org.GetStaffing(area.Selected, today, ct)).ToLookup(r => r.DepartmentId);
        var (trend, byTrend) = await Trends(area, t, notes, ct);
        if (trend is not null) t = t with { StaffingMinPercent = trend.StaffingMinPct };
        var strain = await Strain(area, today, t, notes, ct);
        var hours = await Overtime(area, today, t, notes, ct);
        var vacancies = await sections.Vacancies(area, false, false, ct);
        var openVacancies = vacancies?.Items.ToLookup(v => v.DepartmentId);

        var names = area.Tree.ToDictionary(d => d.Id, d => d.Name);
        var rows = new List<DepartmentRisksDto>();
        foreach (var node in area.Tree.Where(d => area.Selected.Contains(d.Id)))
        {
            var planned = staffing[node.Id].Sum(r => r.PlannedRate);
            var filled = staffing[node.Id].Sum(r => r.FilledFte);
            var d = byTrend.GetValueOrDefault(node.Id);
            var s = strain.GetValueOrDefault(node.Id);
            var o = hours.GetValueOrDefault(node.Id);
            // Вузол без власних ставок і людей (лише підпорядковані) ризиків не має: його підрозділи — окремі рядки.
            if (planned <= 0 && s is null && d is null && !staffing[node.Id].Any()) continue;
            var facts = new RiskFacts(d is null ? null : d.AverageHeadcount, d?.Exits ?? 0, d?.ExitsRecent ?? 0, d?.StaffingMonths ?? 0, d?.MonthsBelow ?? 0, d?.Streak ?? 0,
                planned, filled, s?.People, s?.FrequentSick ?? 0, s?.BalanceKnown ?? 0, s?.BalanceAbove ?? 0, o?.People, o?.Above ?? 0);
            var visible = vacancies is not null && vacancies.Source.Ids.Contains(node.Id);
            var open = visible ? openVacancies![node.Id].ToList() : null;
            rows.Add(new DepartmentRisksDto(node.Id, node.Name, node.ParentId is { } p ? names.GetValueOrDefault(p) : null, planned, filled,
                CabinetMetrics.FillPercent(planned, filled), open?.Count, open?.Count(v => CabinetMetrics.AgeDays(today, v.OpenedAt) >= OldVacancyDays),
                RiskRules.Evaluate(facts, t)));
        }
        var ordered = rows.OrderByDescending(r => r.Risks.Count(x => x.State == RiskStates.Fired)).ThenBy(r => r.Name, StringComparer.CurrentCulture)
            .ThenBy(r => r.DepartmentId).ToList();
        return new RisksDto(today, trend?.LastMonth, true, null, t, OldVacancyDays, notes, ordered.Take(MaxDepartments).ToList(), ordered.Count, ordered.Count > MaxDepartments);
    }

    private async Task<(DepartmentTrends?, IReadOnlyDictionary<Guid, DepartmentTrend>)> Trends(
        CabinetArea area, RiskThresholdsDto t, List<RiskNoteDto> notes, CancellationToken ct)
    {
        var none = new Dictionary<Guid, DepartmentTrend>();
        var source = await resolver.Source(area, ReportsPermissionCodes.MetricsRead, ct);
        var data = source.Ids.Count == 0 ? null : await trends.Read(source.Ids, t.TurnoverRecentMonths, ct);
        if (data is null)
        {
            notes.Add(new(RiskNotes.MetricsUnavailable, null));
            return (null, none);
        }
        if (data.LastMonth is null)
        {
            notes.Add(new(RiskNotes.MetricsMissing, null));
            return (data, none);
        }
        if (data.Months < 12) notes.Add(new(RiskNotes.HistoryShort, data.Months));
        if (data.ApproximateMonths > 0) notes.Add(new(RiskNotes.HistoryApproximate, data.ApproximateMonths));
        if (data.Items.Count > 0 && data.Items.All(i => i.Exits == 0)) notes.Add(new(RiskNotes.NoExits, null));
        return (data, data.Items.ToDictionary(i => i.DepartmentId));
    }

    private async Task<IReadOnlyDictionary<Guid, DepartmentStrain>> Strain(
        CabinetArea area, DateOnly today, RiskThresholdsDto t, List<RiskNoteDto> notes, CancellationToken ct)
    {
        var none = new Dictionary<Guid, DepartmentStrain>();
        var source = await sections.AbsencesAvailable(ct) ? await resolver.Source(area, CabinetSections.AbsencePermission, ct) : SourceScope.None;
        if (source.Ids.Count == 0)
        {
            notes.Add(new(RiskNotes.AbsencesUnavailable, null));
            return none;
        }
        var (freshness, covered) = await sections.AbsenceFreshness(source.Ids, ct);
        if (!freshness.HasAnyImport)
        {
            notes.Add(new(RiskNotes.AbsencesMissing, null));
            return none;
        }
        if (freshness.Partial) notes.Add(new(RiskNotes.AbsencesPartial, freshness.TotalDepartments - freshness.CoveredDepartments));
        var rows = await absences.GetStrain(covered, today.AddYears(-1).AddDays(1), today, t.SickLeaves, t.BalanceDays, ct);
        if (rows.Count > 0 && rows.All(r => r.BalanceKnown == 0)) notes.Add(new(RiskNotes.BalancesMissing, null));
        return rows.ToDictionary(r => r.DepartmentId);
    }

    /// <summary>Понаднормові з табеля — та сама область, що й у відсутностей (<c>manager.absence.read</c>); тогл перевіряє Org.</summary>
    private async Task<IReadOnlyDictionary<Guid, DepartmentOvertime>> Overtime(
        CabinetArea area, DateOnly today, RiskThresholdsDto t, List<RiskNoteDto> notes, CancellationToken ct)
    {
        var source = await resolver.Source(area, CabinetSections.AbsencePermission, ct);
        var data = source.Ids.Count == 0 ? null : await overtime.GetOverview(source.Ids, t.OvertimeHours, today, ct);
        if (data is null)
        {
            notes.Add(new(RiskNotes.OvertimeMissing, null));
            return new Dictionary<Guid, DepartmentOvertime>();
        }
        // Число примітки — місяць табеля як РРРРММ.
        notes.Add(new(RiskNotes.OvertimeMonth, data.Month.Year * 100 + data.Month.Month));
        return data.Items.ToDictionary(i => i.DepartmentId);
    }

    private async Task<RiskThresholdsDto> Thresholds(CancellationToken ct)
    {
        async Task<int> Read(string key, int fallback, int min, int max) => CabinetMetrics.InRange(await settings.Get(key, fallback, ct), min, max, fallback);
        return new RiskThresholdsDto(
            await Read(RiskSettings.TurnoverPct, RiskSettings.DefaultTurnoverPct, 1, 1000),
            await Read(RiskSettings.TurnoverRecentPct, RiskSettings.DefaultTurnoverRecentPct, 1, 1000),
            RiskSettings.RecentMonths,
            await Read(RiskSettings.TurnoverMinExits, RiskSettings.DefaultTurnoverMinExits, 1, 1000),
            await Read(RiskSettings.UnderstaffedMonths, RiskSettings.DefaultUnderstaffedMonths, 1, 12),
            0,
            await AbsenceConfig.BalanceWarnDays(settings, ct),
            await Read(RiskSettings.BalancePct, RiskSettings.DefaultBalancePct, 1, 100),
            await Read(RiskSettings.SickLeaves, RiskSettings.DefaultSickLeaves, 1, 50),
            await Read(RiskSettings.SickPct, RiskSettings.DefaultSickPct, 1, 100),
            await Read(RiskSettings.VacantPct, RiskSettings.DefaultVacantPct, 1, 100),
            await Read(RiskSettings.BurnoutMinSignals, RiskSettings.DefaultBurnoutMinSignals, 1, 3),
            await AnalyticsSettings.ReadMinGroup(settings, ct),
            await Read(RiskSettings.OvertimeHours, RiskSettings.DefaultOvertimeHours, 1, 300),
            await Read(RiskSettings.OvertimePct, RiskSettings.DefaultOvertimePct, 1, 100));
    }
}

/// <summary>Пороги HR-ризиків (Q-366): значення за замовчуванням — припущення, підтверджує HR.</summary>
public static class RiskSettings
{
    public const int RecentMonths = 3;
    public const string TurnoverPct = "manager-cabinet.risk.turnover-pct";
    public const int DefaultTurnoverPct = 25;
    public const string TurnoverRecentPct = "manager-cabinet.risk.turnover-recent-pct";
    public const int DefaultTurnoverRecentPct = 10;
    public const string TurnoverMinExits = "manager-cabinet.risk.turnover-min-exits";
    public const int DefaultTurnoverMinExits = 3;
    public const string UnderstaffedMonths = "manager-cabinet.risk.understaffed-months";
    public const int DefaultUnderstaffedMonths = 3;
    public const string BalancePct = "manager-cabinet.risk.vacation-people-pct";
    public const int DefaultBalancePct = 30;
    public const string SickLeaves = "manager-cabinet.risk.sick-leaves";
    public const int DefaultSickLeaves = 3;
    public const string SickPct = "manager-cabinet.risk.sick-people-pct";
    public const int DefaultSickPct = 20;
    public const string VacantPct = "manager-cabinet.risk.vacant-pct";
    public const int DefaultVacantPct = 20;
    public const string OvertimeHours = "manager-cabinet.risk.overtime-hours";
    public const int DefaultOvertimeHours = 20;
    public const string OvertimePct = "manager-cabinet.risk.overtime-people-pct";
    public const int DefaultOvertimePct = 20;
    public const string BurnoutMinSignals = "manager-cabinet.risk.burnout-min-signals";
    public const int DefaultBurnoutMinSignals = 2;

    public static readonly IReadOnlyList<Hrm.Platform.Modules.SettingDefinition> Definitions =
    [
        Int(TurnoverPct, "HR-ризики: плинність підрозділу за 12 місяців, від якої є ризик, %", DefaultTurnoverPct, 1, 1000),
        Int(TurnoverRecentPct, "HR-ризики: частка звільнених за останні 3 місяці, від якої є ризик, %", DefaultTurnoverRecentPct, 1, 1000),
        Int(TurnoverMinExits, "HR-ризики: найменша кількість звільнень, щоб говорити про масову плинність", DefaultTurnoverMinExits, 1, 1000),
        Int(UnderstaffedMonths, "HR-ризики: скільки місяців поспіль бракує людей, щоб вважати це постійним", DefaultUnderstaffedMonths, 1, 12),
        Int(ManagerCabinetSettings.VacationBalanceWarnDays, "Кабінет керівника: залишок відпустки, від якого він завеликий, днів", ManagerCabinetSettings.DefaultVacationBalanceWarnDays, 1, 366),
        Int(BalancePct, "HR-ризики: частка працівників із завеликим залишком відпустки, від якої є ознака вигорання, %", DefaultBalancePct, 1, 100),
        Int(SickLeaves, "HR-ризики: скільки лікарняних за рік вважати частими", DefaultSickLeaves, 1, 50),
        Int(SickPct, "HR-ризики: частка працівників із частими лікарняними, від якої є ознака вигорання, %", DefaultSickPct, 1, 100),
        Int(VacantPct, "HR-ризики: частка незаповнених ставок, від якої є ознака вигорання, %", DefaultVacantPct, 1, 100),
        Int(OvertimeHours, "HR-ризики: скільки годин понад норму на місяць вважати багатьма (припущення)", DefaultOvertimeHours, 1, 300),
        Int(OvertimePct, "HR-ризики: частка працівників із багатьма годинами понад норму, від якої є ознака вигорання, % (припущення)", DefaultOvertimePct, 1, 100),
        Int(BurnoutMinSignals, "HR-ризики: скільки ознак одночасно означають ризик вигорання (з чотирьох)", DefaultBurnoutMinSignals, 1, 3)
    ];

    private static Hrm.Platform.Modules.SettingDefinition Int(string key, string title, int value, int min, int max) =>
        new(key, title, Hrm.Platform.Modules.SettingValueType.Int, value.ToString(System.Globalization.CultureInfo.InvariantCulture), min, max,
            Permission: Hrm.Platform.Modules.SettingDefinition.HrPolicyPermission);
}
