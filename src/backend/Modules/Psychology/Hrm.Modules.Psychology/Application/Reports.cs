using System.Security.Cryptography;
using System.Text.Json;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Psychology.Domain;
using Hrm.Modules.Psychology.Infrastructure;
using Hrm.Platform.Analytics;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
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

public sealed record ReportFilters(string? Period, DateOnly? From, DateOnly? To, bool? Mine);

/// <summary><c>Format</c>: <c>xlsx</c> або <c>pdf</c>.</summary>
public sealed record ReportExportRequest(ReportFilters Filters, string Format);

public sealed record ReportFile(byte[] Content, string ContentType, string Name);

/// <summary>
/// Звіти служби (TDD reporting-export §3). Числа підприємств — ті самі, що в <see cref="StatsService"/>. Імен, кодів клієнтів і карток немає в жодному профілі.
/// <list type="bullet">
/// <item>HR: підприємства області, підрозділи — лише в консультаціях; прихований підрозділ не називається (сама назва — вже факт звернення).</item>
/// <item>Служба: підсумки, розрізи й навантаження психологів. Число про людей видно, лише коли його видно в кожному підприємстві, де такі люди є:
/// тоді воно — сума клітинок звіту HR і нічого нового не відкриває. Кількість консультацій, процедур, заходів і годин — навантаження, без порогу.</item>
/// <item>Власна діяльність: без порогу (свої картки психолог бачить і так), крім оцінок опитувань — вони анонімні й для ведучого.</item>
/// </list>
/// </summary>
public sealed class ReportsService(
    PsychDbContext db, StatsService stats, PsychSettings settings, PsychGate gate, PsychCrypto crypto, PsychAccessLogger log, IEmployeeDirectory org,
    IFeatureToggles toggles, TimeProvider time, ICurrentUser user)
{
    private const int MaxCustomDays = 366;
    private const string NoEnterprise = "Без підприємства";
    private const string NoDepartment = "Підрозділ не вказано";
    private const string OtherDepartments = "Інші підрозділи (малі групи)";
    private const string TopicsNote = "У консультації може бути кілька тем, тому сума часток буває більшою за 100 %.";
    private const string ParticipantsNote = "Учасник, який був на заходах різних видів, рахується в кожному виді.";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    public const string ExportLimit = "report_export_limit";

    public async Task<ReportDto> ForHr(string code, string? period, DateOnly? from, CancellationToken ct) => await View(await Hr(code, period, from, ct), ct);

    public async Task<ReportDto> ForService(string code, string? period, DateOnly? from, DateOnly? to, bool mine, CancellationToken ct) =>
        await View(await Service(code, period, from, to, mine, ct), ct);

    public async Task<ReportFile> ExportForHr(string code, ReportExportRequest r, CancellationToken ct)
    {
        await CheckExport(r, ct);
        return await Export(await Hr(code, r.Filters.Period, r.Filters.From, ct), r.Format, ct);
    }

    public async Task<ReportFile> ExportForService(string code, ReportExportRequest r, CancellationToken ct)
    {
        await gate.RequireStaff(ct);
        await CheckExport(r, ct);
        return await Export(await Service(code, r.Filters.Period, r.Filters.From, r.Filters.To, r.Filters.Mine == true, ct), r.Format, ct);
    }

    private sealed record Built(ReportDto Report, string StaffKind);

    private async Task<Built> Hr(string code, string? period, DateOnly? from, CancellationToken ct)
    {
        var scope = await Scope(code, ReportProfiles.Hr, period, from, null, null, ct);
        var enterprises = await stats.VisibleEnterprises(ct);
        return new Built(Dto(scope, await HrSections(scope, enterprises.OrderBy(e => e.Name).ToList(), ct)), PsychAccessLogger.HrKind);
    }

    private async Task<Built> Service(string code, string? period, DateOnly? from, DateOnly? to, bool mine, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var own = mine || !me.IsLead;
        var scope = await Scope(code, own ? ReportProfiles.Own : ReportProfiles.Service, period, from, to, own ? me.Id : null, ct);
        return new Built(Dto(scope, await ServiceSections(scope, ct)), me.Kind);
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
        if (anchor.Year is < 2000 or > 2100 || to?.Year is < 2000 or > 2100) throw PsychErrors.Invalid("Дата має бути між 2000 і 2100 роками.");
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
    private async Task<ReportDto> View(Built built, CancellationToken ct)
    {
        var r = built.Report;
        await log.Write(built.StaffKind, AccessActions.List, AccessEntityTypes.Report, [], ct,
            JsonSerializer.Serialize(new { code = r.Code, profile = r.Profile, period = r.Period, from = r.From, to = r.To }, Json));
        return r;
    }

    private ReportDto Dto(ReportScope s, IReadOnlyList<ReportSection> sections) =>
        new(s.Code, ReportCodes.Titles[s.Code], s.Profile, s.Period, s.Start, s.End.AddDays(-1), s.MinGroup, time.GetUtcNow(), sections);

    /// <summary>
    /// Формат і годинний ліміт користувача — за журналом експортів, тож він спільний для всіх екземплярів застосунку. Одночасні запити можуть трохи
    /// його перевищити: ліміт стримує масове вивантаження, а не рахує точно.
    /// </summary>
    private async Task CheckExport(ReportExportRequest r, CancellationToken ct)
    {
        if (r.Format is not (ReportFiles.Xlsx or ReportFiles.Pdf)) throw PsychErrors.Invalid("Формат файлу: xlsx або pdf.");
        if (r.Filters is null) throw PsychErrors.Invalid("Вкажіть фільтри звіту.");
        var limit = await settings.ReportExportsPerHour(ct);
        var since = time.GetUtcNow().AddHours(-1);
        var done = await db.AccessLog.AsNoTracking().CountAsync(l => l.UserId == user.UserId && l.Action == AccessActions.Export && l.EntityType == AccessEntityTypes.Report && l.OccurredAt > since, ct);
        if (done >= limit) throw new AppException(ExportLimit, $"За годину можна вивантажити не більше {limit} звітів. Спробуйте пізніше.", StatusCodes.Status429TooManyRequests);
    }

    /// <summary>Файл з того самого DTO, що й екран. У журналі — хеш файлу: за ним упізнають вивантаження, звідки стався витік.</summary>
    private async Task<ReportFile> Export(Built built, string format, CancellationToken ct)
    {
        var r = built.Report;
        var content = ReportFiles.Render(format, r, user.Name);
        await log.Write(built.StaffKind, AccessActions.Export, AccessEntityTypes.Report, [], ct, JsonSerializer.Serialize(new
        {
            code = r.Code, format, filters = new { profile = r.Profile, period = r.Period, from = r.From, to = r.To },
            rowCount = r.Sections.Sum(s => s.Rows.Count), sha256 = Convert.ToHexStringLower(SHA256.HashData(content))
        }, Json));
        return new ReportFile(content, ReportFiles.ContentType(format), $"psych-{r.Code}-{r.From:yyyy-MM-dd}-{r.To:yyyy-MM-dd}.{format}");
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
                        var (events, participants) = OtherGroups(groups[e.Id]);
                        cells.AddRange([Cell(bst?.Events), Cell(bst?.Participants), events, participants]);
                    }
                    if (s.Assessments)
                        foreach (var type in ActivityTypes.All)
                        {
                            var mine = procedures.Where(p => p.EnterpriseId == e.Id && p.ActivityType == type).ToList();
                            cells.Add(mine.Count == 0 || ProcedureTable(s).Hidden(mine) ? Hidden : Cell(mine.Count));
                        }
                    return new ReportRow(e.Id.ToString(), null, e.Name, cells);
                }).ToList();
                return [new ReportSection("enterprises", "За підприємствами", "Підприємство", columns, rows, s.Groups ? ParticipantsNote : null)];
            }
        }
    }

    /// <summary>
    /// Заходи, крім БСТ, одним числом — сума видимих клітинок за видами; прихований хоч один вид ховає суму. Людина, яка була на двох видах,
    /// рахується в кожному: число різних людей за всіма видами відкрило б, скільки осіб відвідали лише один із них.
    /// </summary>
    private static (ReportCell Events, ReportCell Participants) OtherGroups(EnterpriseGroupStatsDto dto)
    {
        var kinds = dto.ByKind?.Where(k => k.Key != GroupKinds.BstGroup).Select(k => k.Value).ToList() ?? [];
        return kinds.Count == 0 || kinds.Any(k => k.Suppressed) ? (Hidden, Hidden) : (Cell(kinds.Sum(k => k.Events)), Cell(kinds.Sum(k => k.Participants)));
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
                // Етапи ділять ветеранів, тож за період, де категорію приховано, приховано й усі етапи.
                bool VeteransHidden(string period, DateOnly from)
                {
                    var slice = Table(s).Slice(rows, period, from);
                    var view = hr.At(period, from);
                    return new ReportTable<StatRow>(period, from, s.Min, r => r.ClientId, r => r.HeldOn)
                        .HiddenKeys(slice, r => r.Category, view.Residual(slice, r => r.Category, e => e.ByCategory)).Contains(ClientCategories.Veteran);
                }
                var sections = new List<ReportSection>
                {
                    ConsultationTotals(s, rows, hr),
                    ConsultationCells(s, "category", "За категоріями", "Категорія", rows, r => r.Category, Categories, hr.Residual(rows, r => r.Category, e => e.ByCategory)),
                    ConsultationCells(s, "format", "За форматом", "Формат", rows, r => r.Format, FormatTitles, hr.Residual(rows, r => r.Format, e => e.ByFormat)),
                    await ServiceTopics(s, rows, hr, ct),
                    // Етап ветерана — лише служба (Q-316).
                    ConsultationCells(s, "veteranStage", "Етап шляху ветерана", "Етап", rows.Where(r => r.Category == ClientCategories.Veteran).ToList(),
                        r => r.VeteranStage ?? "none", Stages, [], VeteransHidden)
                };
                var table = Table(s);
                var hidden = table.HiddenKeys(rows, r => r.EnterpriseId.ToString(), hr.Hidden(rows));
                sections.Add(new ReportSection("enterprises", "За підприємствами", "Підприємство", [Count("consultations", "Консультації"), Count("clients", "Унікальні клієнти")],
                    Listed(s, enterprises, rows, r => r.EnterpriseId).Select(e =>
                    {
                        var mine = rows.Where(r => r.EnterpriseId == e.Id).ToList();
                        return new ReportRow(e.Id.ToString(), null, e.Name, mine.Count == 0 || hidden.Contains(e.Id.ToString()) ? [Hidden, Hidden] : [Cell(mine.Count), Cell(table.Subjects(mine))]);
                    }).Where(Shown).ToList(), null));
                sections.Add(await Departments(s, enterprises.Where(e => rows.Any(r => r.EnterpriseId == e.Id) && !hidden.Contains(e.Id.ToString())).ToList(), rows, ct));
                if (service) sections.Add(await Workload(s, rows, [], [], ct));
                return sections;
            }
            case ReportCodes.Diagnostics or ReportCodes.Interviews:
            {
                var rows = await Procedures(s, Activity(s.Code), null, ct);
                var table = ProcedureTable(s);
                var perEnterprise = CandidateCells(s, rows);
                var residual = rows.Where(r => !perEnterprise.TryGetValue(r.EnterpriseId, out var hidden) || hidden.Contains(r.Conclusion)).ToList();
                var sections = new List<ReportSection>
                {
                    new("totals", "Разом", "Показник", [Count("value", "Значення")],
                    [
                        new("procedures", null, ReportCodes.Titles[s.Code], [Cell(rows.Count)]),
                        new("candidates", null, "Унікальні кандидати", [CandidateTotal(s, rows)])
                    ], null),
                    Rows(table, "conclusions", "За висновками", "Висновок", rows, r => r.Conclusion, Conclusions, residual),
                    CandidateSection(s, Listed(s, enterprises, rows, r => r.EnterpriseId).ToList(), rows)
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
                    KindSection(s, enterprises, events, all),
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
                    var hiddenKinds = KindsHidden(enterprises, all, s.CheckPeriod, s.Start, s.Min);
                    foreach (var (key, title, participants, isBst) in new[] { ("bst", "Сеанси БСТ", "Учасники сеансів БСТ", true), ("trainings", "Тренінги й заходи", "Учасники тренінгів і заходів", false) })
                    {
                        // Сума видимих видів, як у звіті HR: прихований вид ховає суму.
                        var kinds = all.Where(r => r.Kind == GroupKinds.BstGroup == isBst).GroupBy(r => r.Kind).ToList();
                        rows.Add(new(key, null, title, [Cell(events.Count(e => e.Kind == GroupKinds.BstGroup == isBst))]));
                        rows.Add(new(key + "Participants", null, participants, [Value(s, kinds.Sum(k => GroupTable(s).Subjects(k)), kinds.Any(k => hiddenKinds.Contains(k.Key)))]));
                    }
                }
                if (s.Assessments)
                {
                    procedures = await Procedures(s, null, null, ct);
                    rows.Add(new("diagnostics", null, "Психодіагностики кандидатів", [Cell(procedures.Count(p => p.ActivityType == ActivityTypes.Diagnostics))]));
                    rows.Add(new("interviews", null, "Співбесіди кандидатів", [Cell(procedures.Count(p => p.ActivityType == ActivityTypes.Interview))]));
                    rows.Add(new("candidates", null, "Унікальні кандидати", [CandidateUnion(s, procedures)]));
                }
                var sections = new List<ReportSection>
                {
                    new("totals", "Показники", "Показник", [Count("value", "Значення")], rows, s.Groups ? ParticipantsNote : null),
                    ConsultationCells(s, "category", "Розподіл консультацій", "Категорія", consultations, r => r.Category, Categories, hr.Residual(consultations, r => r.Category, e => e.ByCategory))
                };
                if (service) sections.Add(await Workload(s, consultations, procedures, events, ct));
                return sections;
            }
        }
    }

    /// <summary>
    /// Що з цих самих рядків показує звіт HR (клієнти без підприємства — як окреме підприємство). Рядок, якого там не видно, ховає клітинку служби.
    /// Для власної діяльності нічого не ховається.
    /// </summary>
    private sealed class HrCells(IReadOnlyDictionary<Guid, EnterpriseStatsDto>? cells, Func<string, DateOnly, HrCells> at)
    {
        public HrCells At(string period, DateOnly from) => at(period, from);

        private List<StatRow> Rows(IEnumerable<StatRow> rows, Func<EnterpriseStatsDto, StatRow, bool> visible) =>
            cells is null ? [] : rows.Where(r => !cells.TryGetValue(r.EnterpriseId, out var e) || e.Suppressed || !visible(e, r)).ToList();

        public List<StatRow> Hidden(IEnumerable<StatRow> rows) => Rows(rows, (_, _) => true);

        public List<StatRow> Residual(IEnumerable<StatRow> rows, Func<StatRow, string> key, Func<EnterpriseStatsDto, IReadOnlyDictionary<string, StatCell>?> dimension) =>
            Rows(rows, (e, r) => dimension(e)?.GetValueOrDefault(key(r)) is { Suppressed: false });

        public List<StatRow> TopicResidual(IEnumerable<StatRow> topicRows) => Rows(topicRows, (e, r) => e.Topics?.Any(t => t.Code == r.TopicCode) == true);

        public List<StatRow> RepeatResidual(IEnumerable<StatRow> repeat) => Rows(repeat, (e, _) => e.Repeat is { Suppressed: false });
    }

    private async Task<HrCells> HrView(ReportScope s, List<EnterpriseInfo> enterprises, List<StatRow> rows, CancellationToken ct)
    {
        var topicRows = await stats.WithTopics(rows, ct);
        var titles = await stats.TopicTitles(ct);
        HrCells At(string period, DateOnly from) => new(s.Profile == ReportProfiles.Own ? null
            : EnterpriseCells(enterprises, Table(s).Slice(rows, period, from), Table(s).Slice(topicRows, period, from), titles, period, from, s.Min).ToDictionary(e => e.EnterpriseId), At);
        return At(s.CheckPeriod, s.Start);
    }

    private static ReportSection ConsultationTotals(ReportScope s, List<StatRow> rows, HrCells hr)
    {
        var table = Table(s);
        var repeat = rows.Where(r => r.VisitType == VisitTypes.Repeat).ToList();
        return new ReportSection("totals", "Разом", "Показник", [Count("value", "Значення")],
        [
            new("consultations", null, "Консультації", [Cell(rows.Count)]),
            new("clients", null, "Унікальні клієнти", [Value(s, table.Subjects(rows), hr.Hidden(rows).Count > 0)]),
            new("repeat", null, "Клієнти з повторними зверненнями", [Value(s, table.Subjects(repeat), hr.RepeatResidual(repeat).Count > 0)])
        ], null);
    }

    private static ReportSection ConsultationCells(ReportScope s, string key, string title, string rowTitle, List<StatRow> rows, Func<StatRow, string> by,
        IReadOnlyDictionary<string, string> titles, List<StatRow> residual,
        Func<string, DateOnly, bool>? allHidden = null) => Rows(Table(s), key, title, rowTitle, rows, by, titles, residual, allHidden);

    private async Task<ReportSection> ServiceTopics(ReportScope s, List<StatRow> rows, HrCells hr, CancellationToken ct)
    {
        var topicRows = await stats.WithTopics(rows, ct);
        var titles = await stats.TopicTitles(ct);
        var hidden = hr.TopicResidual(topicRows).Select(r => r.TopicCode!).ToHashSet();
        // «Усі звернення − з темою» не має відкривати малу групу без неї.
        var table = Table(s);
        if (s.Min > 1)
            foreach (var topic in topicRows.GroupBy(r => r.TopicCode!).Where(g => !hidden.Contains(g.Key)).ToList())
            {
                var with = topic.Select(r => r.ConsultationId).ToHashSet();
                if (table.Hidden(rows.Where(r => !with.Contains(r.ConsultationId)).ToList())) hidden.Add(topic.Key);
            }
        var counts = topicRows.GroupBy(r => r.TopicCode!).ToDictionary(g => g.Key, g => g.Count());
        // Під порогом перелічуються всі теми довідника: відсутній рядок означав би «нікого», а прихований — «один-чотири».
        var rowsOut = (s.Min > 1 ? titles.Keys.Union(counts.Keys) : counts.Keys).Select(t => (Code: t, Title: titles.GetValueOrDefault(t, t), Count: counts.GetValueOrDefault(t), Hide: s.Min > 1 && (hidden.Contains(t) || !counts.ContainsKey(t))))
            .OrderBy(t => t.Hide).ThenByDescending(t => t.Hide ? 0 : t.Count).ThenBy(t => t.Title, StringComparer.Ordinal);
        return new ReportSection("topics", "За темами", "Тема", [Count("consultations", "Консультації"), Percent("share", "Частка звернень")],
            rowsOut.Select(t => new ReportRow(t.Code, null, t.Title, t.Hide ? [Hidden, Hidden] : [Cell(t.Count), Cell(Share(t.Count, rows.Count))])).ToList(), TopicsNote);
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
        return EnterpriseCells(enterprises, rows, topicRows, titles, s.CheckPeriod, s.Start, s.Min);
    }

    private static List<EnterpriseStatsDto> EnterpriseCells(List<EnterpriseInfo> enterprises, List<StatRow> rows, List<StatRow> topicRows, IReadOnlyDictionary<string, string> titles,
        string period, DateOnly start, int min) =>
        enterprises.Select(e => StatsService.Enterprise(e, period, start, min, rows.Where(r => r.EnterpriseId == e.Id).ToList(), topicRows.Where(r => r.EnterpriseId == e.Id).ToList(), titles)).ToList();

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
            // Місяць, де приховано все підприємство, приховує й усі його підрозділи.
            var hidden = table.HiddenKeys(mine, Department, allHidden: (period, from) => table.HiddenAt(mine, period, from));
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
        return rows.GroupBy(r => r.EnterpriseId).Where(g => !table.Hidden(g.ToList()))
            .ToDictionary(g => g.Key, g => table.HiddenKeys(g.ToList(), r => r.Conclusion, allHidden: (period, from) => table.HiddenAt(g.ToList(), period, from)));
    }

    /// <summary>
    /// Унікальні кандидати служби: видно, коли видно в кожному підприємстві. Кандидати кількох підприємств — окрема група: «сума підприємств −
    /// разом» відкриває її розмір.
    /// </summary>
    private static ReportCell CandidateTotal(ReportScope s, List<ProcedureRow> rows)
    {
        var table = ProcedureTable(s);
        var shared = rows.GroupBy(r => r.Subject).Where(g => g.Select(r => r.EnterpriseId).Distinct().Count() > 1).SelectMany(g => g).ToList();
        return Value(s, table.Subjects(rows), rows.GroupBy(r => r.EnterpriseId).Any(g => table.Hidden(g.ToList())) || table.Hidden(shared));
    }

    /// <summary>
    /// Кандидат з обома процедурами — одна особа. Поруч з унікальними кожної процедури це число відкриває три групи: лише діагностика, лише
    /// співбесіда, обидві — кожна має бути порожня або не мала.
    /// </summary>
    private static ReportCell CandidateUnion(ReportScope s, List<ProcedureRow> rows)
    {
        var table = ProcedureTable(s);
        var types = rows.GroupBy(r => r.Subject).ToDictionary(g => g.Key, g => g.Select(r => r.ActivityType).Distinct().Count() > 1 ? "both" : g.First().ActivityType);
        return CandidateTotal(s, rows).Suppressed || ActivityTypes.All.Any(t => rows.Any(r => r.ActivityType == t) && CandidateTotal(s, rows.Where(r => r.ActivityType == t).ToList()).Suppressed)
            || rows.GroupBy(r => types[r.Subject]).Any(g => table.Hidden(g.ToList())) ? Value(s, 0, true) : Cell(table.Subjects(rows));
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
                    .. Conclusions.Keys.Select(c => Value(s, mine.Count(r => r.Conclusion == c), hiddenConclusions.Contains(c)))]);
            }).Where(Shown).ToList(), null);
    }

    // ——— Заходи ———

    private sealed record EventRow(Guid Id, string Kind, string Title, Guid? HostStaffId, decimal Hours, int Visits, DateOnly HeldOn);

    private async Task<List<EventRow>> Events(ReportScope s, CancellationToken ct)
    {
        var (lo, hi) = StatsService.Window(s.Start, s.End);
        return (await db.GroupEvents.AsNoTracking()
                .Where(e => e.Status == GroupStatuses.Held && e.StartsAt >= lo && e.StartsAt < hi && (s.StaffId == null || e.HostStaffId == s.StaffId))
                .Select(e => new { e.Id, e.Kind, e.Title, e.HostStaffId, e.StartsAt, e.EndsAt, e.HeldCount }).ToListAsync(ct))
            .Where(e => BookingRules.KyivDate(e.StartsAt) >= s.Start && BookingRules.KyivDate(e.StartsAt) < s.End)
            .Select(e => new EventRow(e.Id, e.Kind, e.Title, e.HostStaffId, (decimal)(e.EndsAt - e.StartsAt).TotalHours, e.HeldCount ?? 0, BookingRules.KyivDate(e.StartsAt))).ToList();
    }

    /// <summary>Види, унікальних учасників яких служба не показує: хоч в одному підприємстві цей вид приховано (далі — додаткове приховування).</summary>
    private static HashSet<string> KindsHidden(List<EnterpriseInfo> enterprises, List<GroupStatRow> rows, string period, DateOnly start, int min)
    {
        if (min <= 1) return [];
        var visible = StatsService.GroupStats(enterprises, rows, period, start, min).ToDictionary(g => g.EnterpriseId);
        var residual = rows.Where(r => !visible.TryGetValue(r.EnterpriseId, out var g) || g.ByKind?.GetValueOrDefault(r.Kind) is null or { Suppressed: true }).ToList();
        return new ReportTable<GroupStatRow>(period, start, min, r => r.ClientId, r => r.HeldOn).HiddenKeys(rows, r => r.Kind, residual);
    }

    /// <summary>
    /// Відвідування за підрахунком ведучого: ховаються разом з унікальними учасниками, а заходи без списку — за самою кількістю присутніх (кожен
    /// присутній вважається окремою особою), так само з перевіркою підперіодів.
    /// </summary>
    private static bool VisitsHidden(List<EnterpriseInfo> enterprises, string kind, List<EventRow> events, List<GroupStatRow> rows, string period, DateOnly start, int min)
    {
        if (min <= 1) return false;
        if (rows.Any(r => r.Kind == kind) && KindsHidden(enterprises, rows, period, start, min).Contains(kind)) return true;
        var visits = events.Where(e => e.Kind == kind).SelectMany(e => Enumerable.Range(0, Math.Min(e.Visits, min)).Select(_ => (Id: Guid.NewGuid(), e.HeldOn))).ToList();
        return new SmallCellSuppression<(Guid Id, DateOnly HeldOn)>(period, start, min, v => v.Id, v => v.HeldOn).Hidden(visits, (sub, from) =>
        {
            var to = SmallCellSuppression.Period(sub, from).To;
            return VisitsHidden(enterprises, kind, events.Where(e => e.HeldOn >= from && e.HeldOn < to).ToList(), rows.Where(r => r.HeldOn >= from && r.HeldOn < to).ToList(), sub, from, min);
        });
    }

    /// <summary>Види заходів: кількість, відвідування за підрахунком ведучого, унікальні учасники зі списків, години.</summary>
    private static ReportSection KindSection(ReportScope s, List<EnterpriseInfo> enterprises, List<EventRow> events, List<GroupStatRow> all)
    {
        var table = GroupTable(s);
        var hidden = KindsHidden(enterprises, all, s.CheckPeriod, s.Start, s.Min);
        return new ReportSection("kinds", "За видами", "Вид",
            [Count("events", "Заходи"), Count("visits", "Відвідування"), Count("participants", "Унікальні учасники"), Hours("hours", "Години")],
            GroupKinds.All.Where(k => events.Any(e => e.Kind == k)).Select(k =>
            {
                var mine = events.Where(e => e.Kind == k).ToList();
                return new ReportRow(k, null, Kinds[k], [Cell(mine.Count), Value(s, mine.Sum(e => e.Visits), VisitsHidden(enterprises, k, events, all, s.CheckPeriod, s.Start, s.Min)),
                    Value(s, table.Subjects(all.Where(r => r.Kind == k)), hidden.Contains(k)), Cell(Round(mine.Sum(e => e.Hours)))]);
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

    /// <summary>Під порогом нуль не відрізняється від малої групи.</summary>
    private static ReportCell Value(ReportScope s, int value, bool hidden) => s.Min > 1 && (hidden || value == 0) ? Hidden : Cell(value);

    /// <summary>Підприємства розрізу: під порогом — усі (відсутній рядок означав би «нікого»), у власній діяльності — лише з рядками.</summary>
    private static IEnumerable<EnterpriseInfo> Listed<T>(ReportScope s, List<EnterpriseInfo> enterprises, List<T> rows, Func<T, Guid> enterprise) =>
        enterprises.Where(e => s.Min > 1 && e.Id != Guid.Empty || rows.Any(r => enterprise(r) == e.Id));

    /// <summary>Прихований рядок «Без підприємства» не показується: сама його поява означала б, що такі люди є.</summary>
    private static bool Shown(ReportRow row) => row.Key != Guid.Empty.ToString() || row.Cells.Any(c => !c.Suppressed);

    private static ReportTable<StatRow> Table(ReportScope s) => new(s.CheckPeriod, s.Start, s.Min, r => r.ClientId, r => r.HeldOn);
    private static ReportTable<ProcedureRow> ProcedureTable(ReportScope s) => new(s.CheckPeriod, s.Start, s.Min, r => r.Subject, r => r.HeldOn);
    private static ReportTable<GroupStatRow> GroupTable(ReportScope s) => new(s.CheckPeriod, s.Start, s.Min, r => r.ClientId, r => r.HeldOn);

    /// <summary>Розріз служби: усі значення довідника.</summary>
    private static ReportSection Rows<T>(ReportTable<T> table, string key, string title, string rowTitle, List<T> rows, Func<T, string> by, IReadOnlyDictionary<string, string> titles, List<T> residual,
        Func<string, DateOnly, bool>? allHidden = null)
    {
        var hidden = table.HiddenKeys(rows, by, residual, allHidden);
        return new ReportSection(key, title, rowTitle, [Count("count", "Кількість")],
            titles.Select(t => (t.Key, t.Value, Count: rows.Count(r => by(r) == t.Key)))
                .Select(t => new ReportRow(t.Key, null, t.Value, [table.Min > 1 && (hidden.Contains(t.Key) || t.Count == 0) ? Hidden : Cell(t.Count)])).ToList(), null);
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

/// <summary>
/// Правила приховування таблиць звіту поверх <see cref="SmallCellSuppression{TRow}"/>; з порогом 1 нічого не ховає. Підперіоди перевіряються за
/// їхньою готовою відповіддю: клітинка, прихована в місяці з будь-якої причини, не виводиться як «квартал − інші місяці».
/// </summary>
public sealed class ReportTable<T>(string period, DateOnly start, int min, Func<T, Guid> subject, Func<T, DateOnly> date)
{
    private readonly SmallCellSuppression<T> _check = new(period, start, min, subject, date);

    public int Min => min;

    public int Subjects(IEnumerable<T> rows) => rows.Select(subject).Distinct().Count();

    public List<T> Slice(IEnumerable<T> rows, string sub, DateOnly from)
    {
        // Тиждень і довільний період є лише без порогу й підперіодів не мають.
        if (min <= 1) return rows.ToList();
        var to = SmallCellSuppression.Period(sub, from).To;
        return rows.Where(r => date(r) >= from && date(r) < to).ToList();
    }

    private ReportTable<T> At(string sub, DateOnly from) => new(sub, from, min, subject, date);

    /// <summary>Група цілком (підприємство): мала або виводиться з підперіодів.</summary>
    public bool Hidden(IReadOnlyCollection<T> rows) => _check.Hidden(rows, (sub, from) => HiddenAt(rows, sub, from));

    /// <summary>Чи прихована ця група у звіті за підперіод.</summary>
    public bool HiddenAt(IReadOnlyCollection<T> rows, string sub, DateOnly from) =>
        sub == period && from == start ? Hidden(rows) : At(sub, from).Hidden(Slice(rows, sub, from));

    /// <summary>
    /// Приховані ключі розрізу, підсумок якого видно. Ховається мала група; група, хоч один рядок якої не показує звіт HR (<paramref name="residual"/>); усі
    /// групи, коли приховано весь розріз (<paramref name="allHidden"/>); далі — найменші з видимих, доки всі приховані разом не перестануть бути малою
    /// групою й однією групою («підсумок − видимі» = приховані разом).
    /// </summary>
    public HashSet<string> HiddenKeys(IReadOnlyCollection<T> rows, Func<T, string> key, IReadOnlyCollection<T>? residual = null, Func<string, DateOnly, bool>? allHidden = null)
    {
        if (min <= 1) return [];
        var groups = rows.GroupBy(key).ToDictionary(g => g.Key, g => g.ToList());
        if (allHidden?.Invoke(period, start) == true) return groups.Keys.ToHashSet();
        var memo = new Dictionary<(string, DateOnly), HashSet<string>>();
        HashSet<string> Sub(string sub, DateOnly from) => memo.TryGetValue((sub, from), out var known) ? known
            : memo[(sub, from)] = At(sub, from).HiddenKeys(Slice(rows, sub, from), key, null, allHidden);

        var hidden = residual?.Select(key).ToHashSet() ?? [];
        hidden.UnionWith(groups.Where(g => _check.Hidden(g.Value, (sub, from) => Sub(sub, from).Contains(g.Key))).Select(g => g.Key));
        while (hidden.Count > 0 && hidden.Count < groups.Count
               && (hidden.Count == 1 || _check.Hidden(groups.Where(g => hidden.Contains(g.Key)).SelectMany(g => g.Value).ToList())))
            hidden.Add(groups.Where(g => !hidden.Contains(g.Key))
                .OrderBy(g => _check.Composable(g.Value, (sub, from) => Sub(sub, from).Contains(g.Key))).ThenBy(g => Subjects(g.Value)).ThenBy(g => g.Value.Count).ThenBy(g => g.Key, StringComparer.Ordinal).First().Key);
        return hidden;
    }
}
