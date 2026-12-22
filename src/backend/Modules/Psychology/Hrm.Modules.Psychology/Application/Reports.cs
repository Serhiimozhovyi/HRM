using System.Text.Json;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Psychology.Domain;
using Hrm.Modules.Psychology.Infrastructure;
using Hrm.Platform.Analytics;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Psychology.Application;

public static class ReportCodes
{
    public const string Consultations = "consultations";
    public const string Diagnostics = "diagnostics";
    public const string Interviews = "interviews";
    public const string Bst = "bst";
    public const string Trainings = "trainings";
    public const string Activity = "activity";

    public static readonly IReadOnlyDictionary<string, string> Titles = new Dictionary<string, string>
    {
        [Consultations] = "Психологічні консультації",
        [Diagnostics] = "Психодіагностика кандидатів",
        [Interviews] = "Психологічні співбесіди кандидатів",
        [Bst] = "Сеанси БСТ",
        [Trainings] = "Тренінги та заходи",
        [Activity] = "Діяльність психологічного відділу"
    };
}

/// <summary>Кому показано звіт: HR (агрегати області), уся служба (головний психолог), власна діяльність психолога.</summary>
public static class ReportProfiles
{
    public const string Hr = "hr";
    public const string Service = "service";
    public const string Own = "own";
}

/// <summary>Клітинка звіту: число або «&lt; порогу» (<see cref="Suppressed"/>, значення не віддається).</summary>
public sealed record ReportCell(decimal? Value, bool Suppressed);

/// <summary><c>Kind</c>: <c>count</c>, <c>hours</c>, <c>percent</c> (частка 0…1), <c>score</c>.</summary>
public sealed record ReportColumn(string Key, string Title, string Kind);

/// <summary><c>Group</c> — підприємство рядка, коли розділ має два рівні (підрозділи, теми).</summary>
public sealed record ReportRow(string Key, string? Group, string Label, IReadOnlyList<ReportCell> Cells);

public sealed record ReportSection(string Key, string Title, string RowTitle, IReadOnlyList<ReportColumn> Columns, IReadOnlyList<ReportRow> Rows, string? Note);

/// <summary>Звіт БВ-12: готові таблиці з підписами — екран і файл експорту показують рівно ці дані. <c>To</c> — останній день включно.</summary>
public sealed record ReportDto(string Code, string Title, string Profile, string Period, DateOnly From, DateOnly To, int MinGroup, DateTimeOffset GeneratedAt,
    IReadOnlyList<ReportSection> Sections);

/// <summary>
/// Звіти служби (TDD reporting-export §3). Числа підприємств — ті самі, що в <see cref="StatsService"/>. Імен, кодів клієнтів і карток немає в жодному профілі.
/// <list type="bullet">
/// <item>HR: підприємства області, підрозділи — лише в консультаціях; прихований підрозділ не називається (сама назва — вже факт звернення).</item>
/// <item>Служба: підсумки, розрізи й навантаження психологів. Клітинка ховається й тоді, коли з неї та звіту HR виводиться мала група
/// (<see cref="Table{T}.HiddenKeys"/>, <c>residual</c>). Кількість консультацій, заходів і годин — навантаження, без порогу.</item>
/// <item>Власна діяльність: без порогу (свої картки психолог бачить і так), крім оцінок опитувань — вони анонімні й для ведучого.</item>
/// </list>
/// </summary>
public sealed class ReportsService(
    PsychDbContext db, StatsService stats, PsychSettings settings, PsychGate gate, PsychCrypto crypto, PsychAccessLogger log, IEmployeeDirectory org,
    IFeatureToggles toggles, TimeProvider time)
{
    private const int MaxCustomDays = 366;
    private const string NoEnterprise = "Без підприємства";
    private const string NoDepartment = "Підрозділ не вказано";
    private const string OtherDepartments = "Інші підрозділи (малі групи)";
    private const string TopicsNote = "У консультації може бути кілька тем, тому сума часток буває більшою за 100 %.";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    public async Task<ReportDto> ForHr(string code, string? period, DateOnly? from, CancellationToken ct)
    {
        var scope = await Scope(code, ReportProfiles.Hr, period, from, null, null, ct);
        var enterprises = await stats.VisibleEnterprises(ct);
        return await Finish(scope, await HrSections(scope, enterprises.OrderBy(e => e.Name).ToList(), ct), PsychAccessLogger.HrKind, ct);
    }

    public async Task<ReportDto> ForService(string code, string? period, DateOnly? from, DateOnly? to, bool mine, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var own = mine || !me.IsLead;
        var scope = await Scope(code, own ? ReportProfiles.Own : ReportProfiles.Service, period, from, to, own ? me.Id : null, ct);
        return await Finish(scope, await ServiceSections(scope, ct), me.Kind, ct);
    }

    /// <summary><c>Min</c> — поріг клітинок профілю (для власної діяльності 1: приховувати нічого); <c>MinGroup</c> — поріг служби.</summary>
    private sealed record ReportScope(string Code, string Profile, string Period, DateOnly Start, DateOnly End, int Min, int MinGroup, Guid? StaffId, bool Groups, bool Feedback, bool Assessments)
    {
        /// <summary>Тиждень і довільний період є лише у власній діяльності (без порогу), тож підперіодів для захисту немає.</summary>
        public string CheckPeriod => Period is "quarter" or "year" ? Period : "month";
    }

    private async Task<ReportScope> Scope(string code, string profile, string? period, DateOnly? from, DateOnly? to, Guid? staffId, CancellationToken ct)
    {
        if (!ReportCodes.Titles.ContainsKey(code)) throw PsychErrors.NotFound();
        var groups = await toggles.IsEnabled(PsychologyModule.Groups.Key, ct);
        var assessments = await toggles.IsEnabled(PsychologyModule.Assessments.Key, ct);
        if (code is ReportCodes.Bst or ReportCodes.Trainings && !groups || code is ReportCodes.Diagnostics or ReportCodes.Interviews && !assessments)
            throw PsychErrors.NotFound();
        period ??= "month";
        var anchor = from ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), BookingRules.Kyiv).DateTime);
        DateOnly start, end;
        if (period is "week" or "custom")
        {
            // Довільні межі дозволили б відняти один період від іншого й відкрити малу групу.
            if (profile != ReportProfiles.Own) throw PsychErrors.Invalid("Тиждень і довільний період доступні лише у звіті про власну діяльність.");
            if (period == "week") (start, end) = (anchor.AddDays(-(((int)anchor.DayOfWeek + 6) % 7)), anchor.AddDays(7 - ((int)anchor.DayOfWeek + 6) % 7));
            else if (from is { } f && to is { } t && t >= f && t.DayNumber - f.DayNumber < MaxCustomDays) (start, end) = (f, t.AddDays(1));
            else throw PsychErrors.Invalid($"Довільний період: дати «від» і «до», не довше {MaxCustomDays} днів.");
        }
        else (start, end) = SmallCellSuppression.Period(period, anchor);
        var min = await settings.MinGroup(ct);
        return new ReportScope(code, profile, period, start, end, profile == ReportProfiles.Own ? 1 : min, min, staffId, groups,
            groups && await toggles.IsEnabled(PsychologyModule.GroupFeedback.Key, ct), assessments);
    }

    /// <summary>Рядок журналу зберігається до відповіді: збій — 503 без даних.</summary>
    private async Task<ReportDto> Finish(ReportScope s, IReadOnlyList<ReportSection> sections, string staffKind, CancellationToken ct)
    {
        var last = s.End.AddDays(-1);
        var reason = JsonSerializer.Serialize(new { code = s.Code, profile = s.Profile, period = s.Period, from = s.Start, to = last }, Json);
        await log.Write(staffKind, AccessActions.List, AccessEntityTypes.Report, [], ct, reason);
        return new ReportDto(s.Code, ReportCodes.Titles[s.Code], s.Profile, s.Period, s.Start, last, s.MinGroup, time.GetUtcNow(), sections);
    }

    // ——— HR ———

    private async Task<IReadOnlyList<ReportSection>> HrSections(ReportScope s, List<EnterpriseInfo> enterprises, CancellationToken ct)
    {
        var ids = enterprises.Select(e => e.Id).ToList();
        switch (s.Code)
        {
            case ReportCodes.Consultations:
            {
                var rows = await stats.Consultations(s.Start, s.End, ids, null, ct);
                var cells = await EnterpriseCells(s, enterprises, rows, ct);
                return [EnterpriseSection(cells), TopicSection(cells), await Departments(s, enterprises.Where(e => !cells.Single(c => c.EnterpriseId == e.Id).Suppressed).ToList(), rows, ct)];
            }
            case ReportCodes.Diagnostics or ReportCodes.Interviews:
                return [CandidateSection(s, enterprises, await Procedures(s, Activity(s.Code), ids, ct))];
            case ReportCodes.Bst or ReportCodes.Trainings:
            {
                var groups = StatsService.GroupStats(enterprises, await stats.GroupRows(s.Start, s.End, ids, null, ct), s.CheckPeriod, s.Start, s.Min);
                List<ReportSection> sections = [GroupEnterpriseSection(s, groups)];
                if (s.Feedback && await stats.Unrestricted(ct)) sections.Add(FeedbackSection(s, await stats.FeedbackStats(s.Start, s.End, s.MinGroup, null, ct)));
                return sections;
            }
            default:
            {
                var consultations = await EnterpriseCells(s, enterprises, await stats.Consultations(s.Start, s.End, ids, null, ct), ct);
                var groupRows = s.Groups ? await stats.GroupRows(s.Start, s.End, ids, null, ct) : [];
                var groups = StatsService.GroupStats(enterprises, groupRows, s.CheckPeriod, s.Start, s.Min).ToDictionary(g => g.EnterpriseId);
                var procedures = s.Assessments ? await Procedures(s, null, ids, ct) : [];
                var columns = new List<ReportColumn> { Count("consultations", "Консультації"), Count("clients", "Унікальні клієнти") };
                if (s.Groups)
                    columns.AddRange([Count("bst", "Сеанси БСТ"), Count("bstParticipants", "Учасники БСТ"), Count("trainings", "Тренінги й заходи"), Count("trainingParticipants", "Учасники заходів")]);
                if (s.Assessments) columns.AddRange([Count("diagnostics", "Психодіагностики"), Count("interviews", "Співбесіди")]);
                var rows = enterprises.Select(e =>
                {
                    var c = consultations.Single(x => x.EnterpriseId == e.Id);
                    var cells = new List<ReportCell> { Cell(c.Consultations), Cell(c.UniqueClients) };
                    if (s.Groups)
                    {
                        var bst = groups[e.Id].ByKind?.GetValueOrDefault(GroupKinds.BstGroup);
                        var (events, participants) = OtherGroups(s, groupRows.Where(r => r.EnterpriseId == e.Id).ToList(), groups[e.Id]);
                        cells.AddRange([Cell(bst?.Events), Cell(bst?.Participants), events, participants]);
                    }
                    if (s.Assessments)
                        foreach (var type in ActivityTypes.All)
                        {
                            var mine = procedures.Where(p => p.EnterpriseId == e.Id && p.ActivityType == type).ToList();
                            cells.Add(mine.Count == 0 || ProcedureTable(s).Check.Hidden(mine) ? Hidden : Cell(mine.Count));
                        }
                    return new ReportRow(e.Id.ToString(), null, e.Name, cells);
                }).ToList();
                return [new ReportSection("enterprises", "За підприємствами", "Підприємство", columns, rows, null)];
            }
        }
    }

    /// <summary>
    /// Заходи, крім БСТ, одним числом: ховаються, якщо мала вся група або її частина, прихована в розрізі за видами (інакше «разом − видимі
    /// види» відкриє її), чи прихований БСТ («усі заходи − ці» = БСТ).
    /// </summary>
    private static (ReportCell Events, ReportCell Participants) OtherGroups(ReportScope s, List<GroupStatRow> rows, EnterpriseGroupStatsDto dto)
    {
        var mine = rows.Where(r => r.Kind != GroupKinds.BstGroup).ToList();
        if (dto.Suppressed || mine.Count == 0) return (Hidden, Hidden);
        var check = GroupTable(s).Check;
        bool KindHidden(string kind) => dto.ByKind?.GetValueOrDefault(kind) is null or { Suppressed: true };
        var hiddenKinds = mine.Where(r => KindHidden(r.Kind)).ToList();
        if (check.Hidden(mine) || check.Hidden(hiddenKinds) || rows.Any(r => r.Kind == GroupKinds.BstGroup) && KindHidden(GroupKinds.BstGroup)) return (Hidden, Hidden);
        return (Cell(mine.Select(r => r.EventId).Distinct().Count()), Cell(mine.Select(r => r.ClientId).Distinct().Count()));
    }

    // ——— Служба і власна діяльність ———

    private async Task<IReadOnlyList<ReportSection>> ServiceSections(ReportScope s, CancellationToken ct)
    {
        var enterprises = (await org.ListEnterprises(ct)).OrderBy(e => e.Name).Append(new EnterpriseInfo(Guid.Empty, NoEnterprise, [])).ToList();
        var service = s.Profile == ReportProfiles.Service;
        switch (s.Code)
        {
            case ReportCodes.Consultations:
            {
                var rows = await stats.Consultations(s.Start, s.End, null, s.StaffId, ct);
                var hr = await HrView(s, enterprises, rows, ct);
                var sections = new List<ReportSection>
                {
                    ConsultationTotals(s, rows, hr),
                    ConsultationCells(s, "category", "За категоріями", "Категорія", rows, r => r.Category, Categories, hr.Residual(rows, r => r.Category, e => e.ByCategory)),
                    ConsultationCells(s, "format", "За форматом", "Формат", rows, r => r.Format, FormatTitles, hr.Residual(rows, r => r.Format, e => e.ByFormat)),
                    await ServiceTopics(s, rows, hr, ct),
                    // Етап ветерана — лише служба (Q-316).
                    ConsultationCells(s, "veteranStage", "Етап шляху ветерана", "Етап", rows.Where(r => r.Category == ClientCategories.Veteran).ToList(),
                        r => r.VeteranStage ?? "none", Stages, hr.Residual(rows, r => r.Category, e => e.ByCategory).Where(r => r.Category == ClientCategories.Veteran).ToList())
                };
                var table = Table(s);
                var hidden = table.HiddenKeys(rows, r => r.EnterpriseId.ToString());
                sections.Add(new ReportSection("enterprises", "За підприємствами", "Підприємство", [Count("consultations", "Консультації"), Count("clients", "Унікальні клієнти")],
                    enterprises.Where(e => rows.Any(r => r.EnterpriseId == e.Id)).Select(e =>
                    {
                        var mine = rows.Where(r => r.EnterpriseId == e.Id).ToList();
                        return new ReportRow(e.Id.ToString(), null, e.Name, hidden.Contains(e.Id.ToString()) ? [Hidden, Hidden] : [Cell(mine.Count), Cell(table.Subjects(mine))]);
                    }).ToList(), null));
                sections.Add(await Departments(s, enterprises.Where(e => !hidden.Contains(e.Id.ToString())).ToList(), rows, ct));
                if (service) sections.Add(await Workload(s, rows, [], [], ct));
                return sections;
            }
            case ReportCodes.Diagnostics or ReportCodes.Interviews:
            {
                var rows = await Procedures(s, Activity(s.Code), null, ct);
                var table = ProcedureTable(s);
                var perEnterprise = CandidateCells(s, rows);
                var residual = service ? rows.Where(r => !perEnterprise.TryGetValue(r.EnterpriseId, out var hidden) || hidden.Contains(r.Conclusion) || r.EnterpriseId == Guid.Empty).ToList() : [];
                var hiddenEnterprises = rows.Where(r => r.EnterpriseId == Guid.Empty || !perEnterprise.ContainsKey(r.EnterpriseId)).ToList();
                var sections = new List<ReportSection>
                {
                    new("totals", "Разом", "Показник", [Count("value", "Значення")],
                    [
                        new("procedures", null, ReportCodes.Titles[s.Code], [Cell(rows.Count)]),
                        new("candidates", null, "Унікальні кандидати", [table.Total(rows, service ? hiddenEnterprises : [])])
                    ], null),
                    Rows(table, "conclusions", "За висновками", "Висновок", rows, r => r.Conclusion, Conclusions, residual),
                    CandidateSection(s, enterprises.Where(e => rows.Any(r => r.EnterpriseId == e.Id)).ToList(), rows)
                };
                if (service) sections.Add(await Workload(s, [], rows, [], ct));
                return sections;
            }
            case ReportCodes.Bst or ReportCodes.Trainings:
            {
                var bst = s.Code == ReportCodes.Bst;
                var events = (await Events(s, ct)).Where(e => e.Kind == GroupKinds.BstGroup == bst).ToList();
                var all = await stats.GroupRows(s.Start, s.End, null, s.StaffId, ct);
                var groups = StatsService.GroupStats(enterprises, all, s.CheckPeriod, s.Start, s.Min);
                var sections = new List<ReportSection>
                {
                    KindSection(s, events, all, groups),
                    GroupEnterpriseSection(s, service ? groups : groups.Where(g => !g.Suppressed).ToList()),
                    new("titles", "Теми", "Назва", [Count("events", "Заходи"), Hours("hours", "Години")],
                        events.GroupBy(e => e.Title.Trim()).OrderBy(g => g.Key).Select((g, i) => new ReportRow($"title-{i}", null, g.Key, [Cell(g.Count()), Cell(Round(g.Sum(e => e.Hours)))])).ToList(), null)
                };
                if (s.Feedback) sections.Add(FeedbackSection(s, await stats.FeedbackStats(s.Start, s.End, s.MinGroup, s.StaffId, ct)));
                if (service) sections.Add(await Workload(s, [], [], events, ct));
                return sections;
            }
            default:
            {
                var consultations = await stats.Consultations(s.Start, s.End, null, s.StaffId, ct);
                var hr = await HrView(s, enterprises, consultations, ct);
                var rows = ConsultationTotals(s, consultations, hr).Rows.ToList();
                List<EventRow> events = [];
                List<ProcedureRow> procedures = [];
                if (s.Groups)
                {
                    events = await Events(s, ct);
                    var all = await stats.GroupRows(s.Start, s.End, null, s.StaffId, ct);
                    var groups = StatsService.GroupStats(enterprises, all, s.CheckPeriod, s.Start, s.Min);
                    foreach (var (key, title, participants, isBst) in new[] { ("bst", "Сеанси БСТ", "Учасники сеансів БСТ", true), ("trainings", "Тренінги й заходи", "Учасники тренінгів і заходів", false) })
                    {
                        var kinds = KindSection(s, events.Where(e => e.Kind == GroupKinds.BstGroup == isBst).ToList(), all, groups).Rows;
                        var mine = all.Where(r => r.Kind == GroupKinds.BstGroup == isBst).ToList();
                        // Вид, прихований у звіті за заходами, не має виводитися з підсумку.
                        var hiddenKinds = kinds.Where(k => k.Cells[2].Suppressed).Select(k => k.Key).ToHashSet();
                        rows.Add(new(key, null, title, [Cell(events.Count(e => e.Kind == GroupKinds.BstGroup == isBst))]));
                        rows.Add(new(key + "Participants", null, participants, [GroupTable(s).Total(mine, mine.Where(r => hiddenKinds.Contains(r.Kind)).ToList())]));
                    }
                }
                if (s.Assessments)
                {
                    procedures = await Procedures(s, null, null, ct);
                    var table = ProcedureTable(s);
                    var byType = ActivityTypes.All.ToDictionary(t => t, t => procedures.Where(p => p.ActivityType == t).Select(p => p.Subject).ToHashSet());
                    rows.Add(new("diagnostics", null, "Психодіагностики кандидатів", [Cell(procedures.Count(p => p.ActivityType == ActivityTypes.Diagnostics))]));
                    rows.Add(new("interviews", null, "Співбесіди кандидатів", [Cell(procedures.Count(p => p.ActivityType == ActivityTypes.Interview))]));
                    // Кандидат з обома процедурами — одна особа. «Лише діагностика» й «лише співбесіда» виводяться з унікальних у звітах за процедурами.
                    var only = ActivityTypes.All.Select(t => procedures.Where(p => !byType[t].Contains(p.Subject)).ToList());
                    rows.Add(new("candidates", null, "Унікальні кандидати", [only.Any(table.Check.Hidden) ? Hidden : table.Total(procedures, [])]));
                }
                var sections = new List<ReportSection>
                {
                    new("totals", "Показники", "Показник", [Count("value", "Значення")], rows, null),
                    ConsultationCells(s, "category", "Розподіл консультацій", "Категорія", consultations, r => r.Category, Categories, hr.Residual(consultations, r => r.Category, e => e.ByCategory))
                };
                if (service) sections.Add(await Workload(s, consultations, procedures, events, ct));
                return sections;
            }
        }
    }

    /// <summary>Що з цих самих рядків показує звіт HR: усе, чого він не показує, не має виводитися відніманням від підсумку служби.</summary>
    private sealed class HrCells(IReadOnlyDictionary<Guid, EnterpriseStatsDto>? cells)
    {
        public List<StatRow> Hidden(IEnumerable<StatRow> rows) =>
            cells is null ? [] : rows.Where(r => !cells.TryGetValue(r.EnterpriseId, out var e) || e.Suppressed).ToList();

        public List<StatRow> Residual(IEnumerable<StatRow> rows, Func<StatRow, string> key, Func<EnterpriseStatsDto, IReadOnlyDictionary<string, StatCell>?> dimension) =>
            cells is null ? [] : rows.Where(r => !cells.TryGetValue(r.EnterpriseId, out var e) || dimension(e)?.GetValueOrDefault(key(r)) is null or { Suppressed: true }).ToList();

        public List<StatRow> TopicResidual(IEnumerable<StatRow> topicRows) =>
            cells is null ? [] : topicRows.Where(r => !cells.TryGetValue(r.EnterpriseId, out var e) || e.Topics?.Any(t => t.Code == r.TopicCode) != true).ToList();

        public List<StatRow> RepeatResidual(IEnumerable<StatRow> repeat) =>
            cells is null ? [] : repeat.Where(r => !cells.TryGetValue(r.EnterpriseId, out var e) || e.Repeat is null or { Suppressed: true }).ToList();
    }

    private async Task<HrCells> HrView(ReportScope s, List<EnterpriseInfo> enterprises, List<StatRow> rows, CancellationToken ct) => new(
        s.Profile == ReportProfiles.Own ? null : (await EnterpriseCells(s, enterprises.Where(e => e.Id != Guid.Empty).ToList(), rows, ct)).ToDictionary(e => e.EnterpriseId));

    private static ReportSection ConsultationTotals(ReportScope s, List<StatRow> rows, HrCells hr)
    {
        var table = Table(s);
        var clients = table.Total(rows, hr.Hidden(rows));
        var repeat = rows.Where(r => r.VisitType == VisitTypes.Repeat).ToList();
        var repeatIds = repeat.Select(r => r.ClientId).ToHashSet();
        var repeatCell = table.Check.Hidden(rows.Where(r => !repeatIds.Contains(r.ClientId)).ToList()) ? Hidden : table.Total(repeat, hr.RepeatResidual(repeat));
        return new ReportSection("totals", "Разом", "Показник", [Count("value", "Значення")],
        [
            new("consultations", null, "Консультації", [Cell(rows.Count)]),
            new("clients", null, "Унікальні клієнти", [clients]),
            new("repeat", null, "Клієнти з повторними зверненнями", [repeatCell])
        ], null);
    }

    private static ReportSection ConsultationCells(ReportScope s, string key, string title, string rowTitle, List<StatRow> rows, Func<StatRow, string> by,
        IReadOnlyDictionary<string, string> titles, List<StatRow> residual) => Rows(Table(s), key, title, rowTitle, rows, by, titles, residual);

    private async Task<ReportSection> ServiceTopics(ReportScope s, List<StatRow> rows, HrCells hr, CancellationToken ct)
    {
        var table = Table(s);
        var topicRows = await stats.WithTopics(rows, ct);
        var titles = await stats.TopicTitles(ct);
        var hidden = table.HiddenKeys(topicRows, r => r.TopicCode!, hr.TopicResidual(topicRows));
        var cells = topicRows.GroupBy(r => r.TopicCode!).Select(g => (g.Key, Rows: g.Count(),
            Hide: hidden.Contains(g.Key) || StatsService.TopicRestHidden(table.Check, rows, topicRows, g.Key))).ToList();
        return new ReportSection("topics", "За темами", "Тема", [Count("consultations", "Консультації"), Percent("share", "Частка звернень")],
            cells.OrderBy(c => c.Hide).ThenByDescending(c => c.Hide ? 0 : c.Rows).ThenBy(c => titles.GetValueOrDefault(c.Key, c.Key)).Select(c => new ReportRow(c.Key, null,
                titles.GetValueOrDefault(c.Key, c.Key), c.Hide ? [Hidden, Hidden] : [Cell(c.Rows), Cell(Share(c.Rows, rows.Count))])).ToList(), TopicsNote);
    }

    /// <summary>Навантаження психологів (лише керівнику служби): кількість і години без порогу — це робота психолога, а не опис клієнтів.</summary>
    private async Task<ReportSection> Workload(ReportScope s, List<StatRow> consultations, List<ProcedureRow> procedures, List<EventRow> events, CancellationToken ct)
    {
        var staff = await db.Staff.AsNoTracking().Select(x => new { x.Id, x.DisplayName }).ToListAsync(ct);
        var all = s.Code == ReportCodes.Activity;
        var columns = new List<(ReportColumn Column, Func<Guid, decimal> Value)>();
        if (all || s.Code == ReportCodes.Consultations)
        {
            columns.Add((Count("consultations", "Консультації"), id => consultations.Count(r => r.StaffId == id)));
            columns.Add((Hours("consultationHours", "Години консультацій"), id => Round(consultations.Where(r => r.StaffId == id).Sum(r => r.DurationMin ?? 0) / 60m)));
        }
        if (all && s.Assessments || s.Code == ReportCodes.Diagnostics) columns.Add((Count("diagnostics", "Психодіагностики"), id => procedures.Count(p => p.StaffId == id && p.ActivityType == ActivityTypes.Diagnostics)));
        if (all && s.Assessments || s.Code == ReportCodes.Interviews) columns.Add((Count("interviews", "Співбесіди"), id => procedures.Count(p => p.StaffId == id && p.ActivityType == ActivityTypes.Interview)));
        if (all && s.Groups || s.Code is ReportCodes.Bst or ReportCodes.Trainings)
        {
            columns.Add((Count("events", "Групові заходи"), id => events.Count(e => e.HostStaffId == id)));
            columns.Add((Hours("eventHours", "Години заходів"), id => Round(events.Where(e => e.HostStaffId == id).Sum(e => e.Hours))));
        }
        return new ReportSection("staff", "За психологами", "Психолог", columns.Select(c => c.Column).ToList(),
            staff.OrderBy(x => x.DisplayName).Select(x => new ReportRow(x.Id.ToString(), null, x.DisplayName, columns.Select(c => Cell(c.Value(x.Id))).ToList()))
                .Where(r => r.Cells.Any(c => c.Value > 0)).ToList(),
            all || s.Code == ReportCodes.Consultations ? "Години консультацій рахуються лише з карток, де вказано тривалість." : null);
    }

    // ——— Консультації ———

    private async Task<List<EnterpriseStatsDto>> EnterpriseCells(ReportScope s, List<EnterpriseInfo> enterprises, List<StatRow> rows, CancellationToken ct)
    {
        var topicRows = await stats.WithTopics(rows, ct);
        var titles = await stats.TopicTitles(ct);
        var check = StatsService.Check(s.CheckPeriod, s.Start, s.Min);
        return enterprises.Select(e => StatsService.Enterprise(e, check, s.Min, rows.Where(r => r.EnterpriseId == e.Id).ToList(),
            topicRows.Where(r => r.EnterpriseId == e.Id).ToList(), titles)).ToList();
    }

    private static ReportSection EnterpriseSection(List<EnterpriseStatsDto> cells)
    {
        var columns = new List<ReportColumn> { Count("consultations", "Консультації"), Count("clients", "Унікальні клієнти"), Count("repeat", "Повторні клієнти") };
        columns.AddRange(Categories.Select(c => Count(c.Key, c.Value)));
        columns.AddRange(FormatTitles.Select(f => Count(f.Key, f.Value)));
        return new ReportSection("enterprises", "За підприємствами", "Підприємство", columns, cells.Select(e => new ReportRow(e.EnterpriseId.ToString(), null, e.Enterprise,
        [
            Cell(e.Consultations), Cell(e.UniqueClients), Cell(e.Repeat?.Value),
            .. Categories.Keys.Select(c => Cell(e.ByCategory?.GetValueOrDefault(c)?.Value)), .. FormatTitles.Keys.Select(f => Cell(e.ByFormat?.GetValueOrDefault(f)?.Value))
        ])).ToList(), null);
    }

    private static ReportSection TopicSection(List<EnterpriseStatsDto> cells) => new("topics", "За темами", "Тема", [Percent("share", "Частка звернень")],
        cells.SelectMany(e => (e.Topics ?? []).Select(t => new ReportRow($"{e.EnterpriseId}:{t.Code}", e.Enterprise, t.Title, [Cell((decimal)t.Share)]))).ToList(), TopicsNote);

    /// <summary>
    /// Підрозділи видимих підприємств — зі знімка клієнта (назва зашифрована, відкритого id підрозділу в <c>psych</c> немає). Приховані
    /// підрозділи зливаються в один рядок без назв; він сам не менший за поріг, бо «підприємство − видимі підрозділи» відкриває його розмір.
    /// </summary>
    private async Task<ReportSection> Departments(ReportScope s, List<EnterpriseInfo> enterprises, List<StatRow> rows, CancellationToken ct)
    {
        var shown = enterprises.Select(e => e.Id).ToHashSet();
        var clientIds = rows.Where(r => shown.Contains(r.EnterpriseId)).Select(r => r.ClientId).Distinct().ToList();
        var departments = (await db.Clients.AsNoTracking().Where(c => clientIds.Contains(c.Id)).Select(c => new { c.Id, c.OrgSnapshotProtected }).ToListAsync(ct))
            .ToDictionary(c => c.Id, c => crypto.UnprotectJson<OrgSnapshot>("client", c.Id, "org", c.OrgSnapshotProtected)?.Department?.Trim() is { Length: > 0 } d ? d : NoDepartment);
        var table = Table(s);
        var result = new List<ReportRow>();
        foreach (var e in enterprises)
        {
            var mine = rows.Where(r => r.EnterpriseId == e.Id).ToList();
            string Department(StatRow r) => departments[r.ClientId];
            var hidden = table.HiddenKeys(mine, Department);
            result.AddRange(mine.GroupBy(Department).Where(g => !hidden.Contains(g.Key)).OrderBy(g => g.Key)
                .Select((g, i) => new ReportRow($"{e.Id}:{i}", e.Name, g.Key, [Cell(g.Count()), Cell(table.Subjects(g))])));
            if (hidden.Count > 0) result.Add(new ReportRow($"{e.Id}:other", e.Name, OtherDepartments, [Hidden, Hidden]));
        }
        return new ReportSection("departments", "За підрозділами", "Підрозділ", [Count("consultations", "Консультації"), Count("clients", "Унікальні клієнти")], result,
            "Підрозділ — на момент, коли клієнта додано до служби.");
    }

    // ——— Кандидати ———

    /// <summary>Передана процедура кандидата. <c>Subject</c> — кандидат (одна особа в різних заявках), а без звірки — картка.</summary>
    private sealed record ProcedureRow(Guid EnterpriseId, Guid Subject, DateOnly HeldOn, string ActivityType, string Conclusion, Guid StaffId);

    private static string Activity(string code) => code == ReportCodes.Diagnostics ? ActivityTypes.Diagnostics : ActivityTypes.Interview;

    private async Task<List<ProcedureRow>> Procedures(ReportScope s, string? activityType, IReadOnlyCollection<Guid>? enterprises, CancellationToken ct)
    {
        var raw = await (from p in db.AssessmentProcedures.AsNoTracking()
                         join a in db.Assessments.AsNoTracking() on p.AssessmentId equals a.Id
                         where p.Status == AssessmentStatuses.Final && p.HeldOn >= s.Start && p.HeldOn < s.End
                               && (activityType == null || p.ActivityType == activityType) && (s.StaffId == null || p.StaffId == s.StaffId)
                         select new { a.EnterpriseId, a.Id, a.CandidateHash, p.HeldOn, p.ActivityType, p.Conclusion, p.StaffId }).ToListAsync(ct);
        var subjects = raw.Where(r => r.CandidateHash is not null).GroupBy(r => r.CandidateHash!).ToDictionary(g => g.Key, g => g.Min(r => r.Id));
        return raw.Where(r => enterprises is null || r.EnterpriseId is { } id && enterprises.Contains(id))
            .Select(r => new ProcedureRow(r.EnterpriseId ?? Guid.Empty, r.CandidateHash is { } h ? subjects[h] : r.Id, r.HeldOn, r.ActivityType, r.Conclusion ?? "", r.StaffId)).ToList();
    }

    /// <summary>Видимі підприємства → висновки, приховані в них.</summary>
    private static Dictionary<Guid, HashSet<string>> CandidateCells(ReportScope s, List<ProcedureRow> rows)
    {
        var table = ProcedureTable(s);
        return rows.GroupBy(r => r.EnterpriseId).Where(g => !table.Check.Hidden(g.ToList())).ToDictionary(g => g.Key, g => table.HiddenKeys(g.ToList(), r => r.Conclusion));
    }

    /// <summary>Кандидати — лише за підприємством: вакансія з однією-двома заявками розкриває людину (Q-315).</summary>
    private static ReportSection CandidateSection(ReportScope s, List<EnterpriseInfo> enterprises, List<ProcedureRow> rows)
    {
        var table = ProcedureTable(s);
        var visible = CandidateCells(s, rows);
        // Служба бачить і загальну кількість процедур, тож одне приховане підприємство вивелося б відніманням.
        var hidden = s.Profile == ReportProfiles.Service ? table.HiddenKeys(rows, r => r.EnterpriseId.ToString()) : [];
        return new ReportSection("enterprises", "За підприємствами", "Підприємство",
            [Count("procedures", "Процедури"), Count("candidates", "Унікальні кандидати"), .. Conclusions.Select(c => Count(c.Key, c.Value))],
            enterprises.Select(e =>
            {
                var mine = rows.Where(r => r.EnterpriseId == e.Id).ToList();
                if (!visible.TryGetValue(e.Id, out var hiddenConclusions) || hidden.Contains(e.Id.ToString()))
                    return new ReportRow(e.Id.ToString(), null, e.Name, Enumerable.Repeat(Hidden, 2 + Conclusions.Count).ToList());
                return new ReportRow(e.Id.ToString(), null, e.Name, [Cell(mine.Count), Cell(table.Subjects(mine)),
                    .. Conclusions.Keys.Select(c => table.Value(mine.Count(r => r.Conclusion == c), hiddenConclusions.Contains(c)))]);
            }).ToList(), null);
    }

    // ——— Заходи ———

    private sealed record EventRow(Guid Id, string Kind, string Title, Guid? HostStaffId, decimal Hours, int Visits);

    private async Task<List<EventRow>> Events(ReportScope s, CancellationToken ct)
    {
        var (lo, hi) = StatsService.Window(s.Start, s.End);
        return (await db.GroupEvents.AsNoTracking()
                .Where(e => e.Status == GroupStatuses.Held && e.StartsAt >= lo && e.StartsAt < hi && (s.StaffId == null || e.HostStaffId == s.StaffId))
                .Select(e => new { e.Id, e.Kind, e.Title, e.HostStaffId, e.StartsAt, e.EndsAt, e.HeldCount }).ToListAsync(ct))
            .Where(e => BookingRules.KyivDate(e.StartsAt) >= s.Start && BookingRules.KyivDate(e.StartsAt) < s.End)
            .Select(e => new EventRow(e.Id, e.Kind, e.Title, e.HostStaffId, (decimal)(e.EndsAt - e.StartsAt).TotalHours, e.HeldCount ?? 0)).ToList();
    }

    /// <summary>Види заходів: кількість, відвідування за підрахунком ведучого, унікальні учасники зі списків, години.</summary>
    private static ReportSection KindSection(ReportScope s, List<EventRow> events, List<GroupStatRow> all, List<EnterpriseGroupStatsDto> groups)
    {
        var table = GroupTable(s);
        var byEnterprise = groups.ToDictionary(g => g.EnterpriseId);
        // Учасники, яких не показує звіт HR за підприємством і видом.
        var residual = s.Profile == ReportProfiles.Own ? [] : all.Where(r => r.EnterpriseId == Guid.Empty || !byEnterprise.TryGetValue(r.EnterpriseId, out var g)
            || g.ByKind?.GetValueOrDefault(r.Kind) is null or { Suppressed: true }).ToList();
        var hidden = table.HiddenKeys(all, r => r.Kind, residual);
        return new ReportSection("kinds", "За видами", "Вид",
            [Count("events", "Заходи"), Count("visits", "Відвідування"), Count("participants", "Унікальні учасники"), Hours("hours", "Години")],
            GroupKinds.All.Where(k => events.Any(e => e.Kind == k)).Select(k =>
            {
                var mine = events.Where(e => e.Kind == k).ToList();
                var visits = mine.Sum(e => e.Visits);
                return new ReportRow(k, null, Kinds[k], [Cell(mine.Count), table.Value(visits, s.Min > 1 && visits < s.Min), table.Value(table.Subjects(all.Where(r => r.Kind == k)), hidden.Contains(k)), Cell(Round(mine.Sum(e => e.Hours)))]);
            }).ToList(), "Відвідування — кількість присутніх за підрахунком ведучого; унікальні учасники — лише зі списків заходів.");
    }

    private static ReportSection GroupEnterpriseSection(ReportScope s, List<EnterpriseGroupStatsDto> groups)
    {
        var kinds = GroupKinds.All.Where(k => k == GroupKinds.BstGroup == (s.Code == ReportCodes.Bst)).ToList();
        return new ReportSection("enterprises", "За підприємствами", kinds.Count == 1 ? "Підприємство" : "Вид", [Count("events", "Заходи"), Count("participants", "Унікальні учасники")],
            groups.Where(g => g.EnterpriseId != Guid.Empty || !g.Suppressed).SelectMany(g =>
                g.Suppressed ? [new ReportRow(g.EnterpriseId.ToString(), kinds.Count == 1 ? null : g.Enterprise, kinds.Count == 1 ? g.Enterprise : "Усі види", [Hidden, Hidden])]
                : kinds.Where(k => s.Min > 1 || g.ByKind!.ContainsKey(k)).Select(k => new ReportRow($"{g.EnterpriseId}:{k}", kinds.Count == 1 ? null : g.Enterprise, kinds.Count == 1 ? g.Enterprise : Kinds[k],
                    [Cell(g.ByKind!.GetValueOrDefault(k)?.Events), Cell(g.ByKind!.GetValueOrDefault(k)?.Participants)]))).ToList(), null);
    }

    private static ReportSection FeedbackSection(ReportScope s, Dictionary<string, GroupFeedbackStatDto> feedback) => new(
        "feedback", "Зворотний зв'язок", "Вид", [Count("events", "Заходи з оцінками"), Count("responses", "Відповіді"), new ReportColumn("avg", "Середня оцінка", "score")],
        GroupKinds.All.Where(k => k == GroupKinds.BstGroup == (s.Code == ReportCodes.Bst) && feedback.ContainsKey(k))
            .Select(k => new ReportRow(k, null, Kinds[k], [Cell(feedback[k].Events), Cell(feedback[k].Responses), Cell(feedback[k].Avg)])).ToList(),
        $"Лише заходи, де відповіли щонайменше {s.MinGroup} учасників: опитування анонімне.");

    // ——— Спільне ———

    private static readonly ReportCell Hidden = new(null, true);
    private static ReportCell Cell(decimal? value) => value is null ? Hidden : new ReportCell(value, false);
    private static decimal Round(decimal value) => Math.Round(value, 1, MidpointRounding.AwayFromZero);
    private static decimal Share(int part, int total) => total == 0 ? 0 : Math.Round(part / (decimal)total, 3);
    private static ReportColumn Count(string key, string title) => new(key, title, "count");
    private static ReportColumn Hours(string key, string title) => new(key, title, "hours");
    private static ReportColumn Percent(string key, string title) => new(key, title, "percent");

    private static ReportTable<StatRow> Table(ReportScope s) => new(StatsService.Check(s.CheckPeriod, s.Start, s.Min), s.Min, r => r.ClientId);
    private static ReportTable<ProcedureRow> ProcedureTable(ReportScope s) => new(new(s.CheckPeriod, s.Start, s.Min, r => r.Subject, r => r.HeldOn), s.Min, r => r.Subject);
    private static ReportTable<GroupStatRow> GroupTable(ReportScope s) => new(new(s.CheckPeriod, s.Start, s.Min, r => r.ClientId, r => r.HeldOn), s.Min, r => r.ClientId);

    /// <summary>Розріз служби: усі значення довідника; «нікого» й «мало» під порогом виглядають однаково.</summary>
    private static ReportSection Rows<T>(ReportTable<T> table, string key, string title, string rowTitle, List<T> rows, Func<T, string> by, IReadOnlyDictionary<string, string> titles, List<T> residual)
    {
        var hidden = table.HiddenKeys(rows, by, residual);
        return new ReportSection(key, title, rowTitle, [Count("count", "Кількість")],
            titles.Select(t => new ReportRow(t.Key, null, t.Value, [table.Value(rows.Count(r => by(r) == t.Key), hidden.Contains(t.Key))])).ToList(), null);
    }

    private static readonly IReadOnlyDictionary<string, string> Categories = new Dictionary<string, string> { [ClientCategories.Employee] = "Працівники", [ClientCategories.Veteran] = "Ветерани" };
    private static readonly IReadOnlyDictionary<string, string> FormatTitles = new Dictionary<string, string> { [Formats.InPerson] = "Очно", [Formats.Online] = "Онлайн", [Formats.Phone] = "Телефоном" };
    private static readonly IReadOnlyDictionary<string, string> Conclusions = new Dictionary<string, string>
    {
        [AssessmentConclusions.Recommended] = "Рекомендовано", [AssessmentConclusions.Conditional] = "Умовно рекомендовано", [AssessmentConclusions.NotRecommended] = "Не рекомендовано"
    };
    private static readonly IReadOnlyDictionary<string, string> Stages = new Dictionary<string, string>
    {
        ["demobilization"] = "Демобілізація", ["new_employment"] = "Нове працевлаштування", ["adaptation"] = "Адаптація", ["consultation"] = "Консультація", ["none"] = "Не вказано"
    };
    private static readonly IReadOnlyDictionary<string, string> Kinds = new Dictionary<string, string>
    {
        [GroupKinds.BstGroup] = "Груповий сеанс БСТ", [GroupKinds.Training] = "Тренінг", [GroupKinds.Webinar] = "Вебінар", [GroupKinds.Lecture] = "Лекція", [GroupKinds.SupportGroup] = "Група підтримки"
    };
}

/// <summary>Правила приховування таблиць звіту поверх <see cref="SmallCellSuppression{TRow}"/>; з порогом 1 нічого не ховає.</summary>
public sealed class ReportTable<T>(SmallCellSuppression<T> check, int min, Func<T, Guid> subject)
{
    public SmallCellSuppression<T> Check => check;

    public int Subjects(IEnumerable<T> rows) => rows.Select(subject).Distinct().Count();

    /// <summary>
    /// Приховані ключі розрізу, підсумок якого видно. Ховається мала група; група, частина якої (<paramref name="residual"/>) не видна у звіті
    /// HR і мала; далі — найменші з видимих, доки всі приховані разом не перестануть бути малою групою («підсумок − видимі» = приховані разом).
    /// </summary>
    public HashSet<string> HiddenKeys(IReadOnlyCollection<T> rows, Func<T, string> key, IReadOnlyCollection<T>? residual = null)
    {
        var groups = rows.GroupBy(key).ToDictionary(g => g.Key, g => g.ToList());
        var outside = residual?.GroupBy(key).ToDictionary(g => g.Key, g => g.ToList()) ?? [];
        var hidden = groups.Where(g => check.Hidden(g.Value) || outside.TryGetValue(g.Key, out var o) && check.Hidden(o)).Select(g => g.Key).ToHashSet();
        while (hidden.Count > 0 && hidden.Count < groups.Count
               && (hidden.Count == 1 || check.Hidden(groups.Where(g => hidden.Contains(g.Key)).SelectMany(g => g.Value).ToList())))
            hidden.Add(groups.Where(g => !hidden.Contains(g.Key)).OrderBy(g => Subjects(g.Value)).ThenBy(g => g.Value.Count).ThenBy(g => g.Key, StringComparer.Ordinal).First().Key);
        return hidden;
    }

    /// <summary>Унікальні особи всього зрізу; ховаються й тоді, коли мала частина, якої не видно в іншому звіті.</summary>
    public ReportCell Total(IReadOnlyCollection<T> rows, IReadOnlyCollection<T> residual) =>
        Value(Subjects(rows), check.Hidden(rows) || check.Hidden(residual));

    /// <summary>Під порогом нуль не відрізняється від малої групи.</summary>
    public ReportCell Value(int value, bool hidden) => hidden || value == 0 && min > 1 ? new ReportCell(null, true) : new ReportCell(value, false);
}
