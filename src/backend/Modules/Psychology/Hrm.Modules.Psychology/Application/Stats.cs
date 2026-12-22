using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Psychology.Domain;
using Hrm.Modules.Psychology.Infrastructure;
using Hrm.Platform.Analytics;
using Hrm.Platform.Domain;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Psychology.Application;

/// <summary>
/// Клітинка агрегату: значення або «< N» (<see cref="Suppressed"/>), коли клієнтів у групі менше за поріг. Назва в API лишається
/// <c>StatCell</c>: значення мапиться з платформного <see cref="SuppressedCell"/>.
/// </summary>
public sealed record StatCell(int? Value, bool Suppressed)
{
    public static StatCell From(SuppressedCell cell) => new(cell.Value, cell.Suppressed);
}

public sealed record TopicShareDto(string Code, string Title, double Share);

public sealed record EnterpriseStatsDto(
    Guid EnterpriseId, string Enterprise, bool Suppressed, string? Display, int? Consultations, int? UniqueClients, StatCell? Repeat,
    IReadOnlyDictionary<string, StatCell>? ByFormat, IReadOnlyDictionary<string, StatCell>? ByCategory, IReadOnlyList<TopicShareDto>? Topics);

/// <summary>Клітинка виду заходу: кількість проведених заходів і унікальних учасників (обидва null, коли клітинку приховано).</summary>
public sealed record GroupKindStatDto(int? Events, int? Participants, bool Suppressed);

/// <summary>
/// Заходи підприємства (TDD group-events, PR 2): лише <c>held</c>, учасники зі статусом «був», підприємство — з картки клієнта; без імен.
/// Поріг — унікальні учасники (<c>psych.stats.min-group</c>), той самий <see cref="SmallCellSuppression{TRow}"/>, що й для консультацій.
/// </summary>
public sealed record EnterpriseGroupStatsDto(
    Guid EnterpriseId, string Enterprise, bool Suppressed, string? Display, int? Events, int? Participants, IReadOnlyDictionary<string, GroupKindStatDto>? ByKind);

/// <summary>
/// Середня оцінка опитувань за видом заходу (PR 5): лише заходи з закритим вікном і щонайменше <c>MinGroup</c> відповідями кожен; клітинка
/// з сумою відповідей менше порогу прихована. Відповіді не пов'язані з людиною, тож розрізу за підприємством немає.
/// </summary>
public sealed record GroupFeedbackStatDto(int? Events, int? Responses, decimal? Avg, bool Suppressed);

public sealed record StatsDto(string Period, DateOnly From, DateOnly To, int MinGroup, IReadOnlyList<EnterpriseStatsDto> Enterprises,
    IReadOnlyList<EnterpriseGroupStatsDto>? Groups = null, IReadOnlyDictionary<string, GroupFeedbackStatDto>? GroupFeedback = null);

/// <summary>
/// Агрегати для HR і керівництва (БВ-9, БВ-10): підприємства в області <see cref="IDataScope"/>; без імен, підрозділів і психологів;
/// лише календарні періоди (місяць, квартал, рік від їхнього початку). Захист від малих груп — платформний
/// <see cref="SmallCellSuppression{TRow}"/> з власним порогом <c>psych.stats.min-group</c> (не менше 5, суворіший за HR-метрики може бути):
/// <list type="bullet">
/// <item>підприємство з клієнтами менше за поріг не показується; клітинки (формат, категорія, тематика, повторні) — так само;</item>
/// <item>додаткове приховування: якщо в розрізі прихована рівно одна клітинка, ховається й наступна найменша — інакше її
/// значення виводиться відніманням з загальної кількості;</item>
/// <item>віднімання періодів: квартал/рік (і кожна клітинка) не показується, якщо прихований підперіод (місяць, квартал)
/// можна отримати як «період мінус видимі підперіоди».</item>
/// </list>
/// </summary>
public sealed class StatsService(
    PsychDbContext db, PsychSettings settings, IDataScope scope, IEmployeeDirectory org, Hrm.Platform.Features.IFeatureToggles toggles, TimeProvider time)
{
    public async Task<StatsDto> Get(string? period, DateOnly? from, CancellationToken ct)
    {
        period ??= "month";
        var anchor = from ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), BookingRules.Kyiv).DateTime);
        var (start, end) = SmallCellSuppression.Period(period, anchor);
        var min = await settings.MinGroup(ct);

        var visible = await VisibleEnterprises(ct);
        var ids = visible.Select(e => e.Id).ToList();
        var rows = await Consultations(start, end, ids, null, ct);
        var topicRows = await WithTopics(rows, ct);
        var topics = await TopicTitles(ct);
        var check = Check(period, start, min);
        var result = visible.OrderBy(e => e.Name)
            .Select(e => Enterprise(e, check, min, rows.Where(r => r.EnterpriseId == e.Id).ToList(), topicRows.Where(r => r.EnterpriseId == e.Id).ToList(), topics))
            .ToList();
        var groups = await toggles.IsEnabled(PsychologyModule.Groups.Key, ct) ? GroupStats(visible, await GroupRows(start, end, ids, null, ct), period, start, min) : null;
        var feedback = groups is not null && await toggles.IsEnabled(PsychologyModule.GroupFeedback.Key, ct) && await Unrestricted(ct)
            ? await FeedbackStats(start, end, min, null, ct) : null;
        return new StatsDto(period, start, end, min, result, groups, feedback);
    }

    public static SmallCellSuppression<StatRow> Check(string period, DateOnly start, int min) => new(period, start, min, r => r.ClientId, r => r.HeldOn);

    /// <summary>
    /// Завершені консультації періоду (без тем); <paramref name="enterprises"/> = null — усі, разом з клієнтами без підприємства
    /// (<see cref="Guid.Empty"/>); <paramref name="staffId"/> — лише цього психолога.
    /// </summary>
    public async Task<List<StatRow>> Consultations(DateOnly start, DateOnly end, IReadOnlyCollection<Guid>? enterprises, Guid? staffId, CancellationToken ct)
    {
        var query = db.Consultations.AsNoTracking().Where(c => c.Status == ConsultationStatuses.Final && c.HeldOn >= start && c.HeldOn < end);
        if (enterprises is not null) query = query.Where(c => c.EnterpriseId != null && enterprises.Contains(c.EnterpriseId!.Value));
        if (staffId is { } staff) query = query.Where(c => c.StaffId == staff);
        return await query.Select(c => new StatRow(c.EnterpriseId ?? Guid.Empty, c.ClientId, c.HeldOn, c.VisitType, c.Format, c.Category, null, c.Id,
            c.StaffId, c.VeteranStage, c.DurationMin)).ToListAsync(ct);
    }

    /// <summary>
    /// Теми (БВ-17): рядок на пару «консультація × тема»; кількість у клітинці теми = консультації з цією темою, частка — від усіх
    /// консультацій (сума часток може бути понад 100 %). Поріг — за унікальними клієнтами клітинки.
    /// </summary>
    public async Task<List<StatRow>> WithTopics(IReadOnlyCollection<StatRow> rows, CancellationToken ct)
    {
        var byId = rows.ToDictionary(r => r.ConsultationId);
        var ids = byId.Keys.ToList();
        var pairs = await db.ConsultationTopics.AsNoTracking().Where(t => ids.Contains(t.ConsultationId)).Select(t => new { t.ConsultationId, t.TopicCode }).ToListAsync(ct);
        return pairs.Select(t => byId[t.ConsultationId] with { TopicCode = t.TopicCode }).ToList();
    }

    public Task<Dictionary<string, string>> TopicTitles(CancellationToken ct) => db.Topics.AsNoTracking().ToDictionaryAsync(t => t.Code, t => t.Title, ct);

    /// <summary>Агрегат одного підприємства — той самий для <c>/stats</c> і звітів (клітинки, приховані в одному місці, приховані й в іншому).</summary>
    public static EnterpriseStatsDto Enterprise(EnterpriseInfo e, SmallCellSuppression<StatRow> check, int min, List<StatRow> mine, List<StatRow> mineTopics,
        IReadOnlyDictionary<string, string> topics)
    {
        if (mine.Count == 0 || check.Hidden(mine)) return Hidden(e);
        var clients = mine.Select(r => r.ClientId).Distinct().Count();
        var repeat = mine.Where(r => r.VisitType == VisitTypes.Repeat).ToList();
        var repeatClients = repeat.Select(r => r.ClientId).Distinct().Count();
        // Повторні: ховаються і мала група повторних, і мала група «лише первинних» (інакше вона = унікальні − повторні).
        var repeatCell = repeatClients > 0 && (check.Hidden(repeat) || SmallCellSuppression.Suppressed(clients - repeatClients, min) && clients > repeatClients)
            ? new StatCell(null, true) : new StatCell(repeatClients, false);
        return new EnterpriseStatsDto(e.Id, e.Name, false, null, mine.Count, clients, repeatCell,
            Cells(check, mine, r => r.Format), Cells(check, mine, r => r.Category),
            check.Cells(mineTopics, r => r.TopicCode!).Select(t => new TopicShareDto(t.Key, topics.GetValueOrDefault(t.Key, t.Key),
                    t.Value.Suppressed || TopicRestHidden(check, mine, mineTopics, t.Key) ? -1 : Math.Round(t.Value.Value!.Value / (double)mine.Count, 3)))
                .Where(t => t.Share >= 0).OrderByDescending(t => t.Share).ToList());
    }

    /// <summary>
    /// Теми не ділять звернення на частини, тож мала група «без теми X» не має власної клітинки, а виводиться як «усі − X»: тема ховається, якщо її
    /// доповнення непорожнє й приховане (поріг і віднімання підперіодів — ті самі).
    /// </summary>
    public static bool TopicRestHidden(SmallCellSuppression<StatRow> check, IReadOnlyCollection<StatRow> rows, IReadOnlyCollection<StatRow> topicRows, string topic)
    {
        var with = topicRows.Where(r => r.TopicCode == topic).Select(r => r.ConsultationId).ToHashSet();
        return check.Hidden(rows.Where(r => !with.Contains(r.ConsultationId)).ToList());
    }

    /// <summary>Участі «був» у проведених заходах періоду; <paramref name="hostId"/> — лише заходи цього ведучого. Без підприємства — <see cref="Guid.Empty"/>.</summary>
    public async Task<List<GroupStatRow>> GroupRows(DateOnly start, DateOnly end, IReadOnlyCollection<Guid>? enterprises, Guid? hostId, CancellationToken ct)
    {
        // Межі з запасом на добу (Київ ±3 год), точний відбір — за датою Києва в пам'яті.
        var (lo, hi) = Window(start, end);
        var raw = await (from p in db.GroupParticipants.AsNoTracking()
                         join e in db.GroupEvents.AsNoTracking() on p.EventId equals e.Id
                         join c in db.Clients.AsNoTracking() on p.ClientId equals c.Id
                         where e.Status == GroupStatuses.Held && p.Status == GroupParticipantStatuses.Attended
                               && e.StartsAt >= lo && e.StartsAt < hi && (hostId == null || e.HostStaffId == hostId)
                         select new { c.EnterpriseId, p.ClientId, e.Id, e.Kind, e.StartsAt })
            .ToListAsync(ct);
        return raw.Where(r => enterprises is null || r.EnterpriseId is { } id && enterprises.Contains(id))
            .Select(r => new GroupStatRow(r.EnterpriseId ?? Guid.Empty, r.ClientId, r.Id, r.Kind, BookingRules.KyivDate(r.StartsAt)))
            .Where(r => r.HeldOn >= start && r.HeldOn < end).ToList();
    }

    public static (DateTimeOffset Lo, DateTimeOffset Hi) Window(DateOnly start, DateOnly end) =>
        (new DateTimeOffset(start.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).AddDays(-1), new DateTimeOffset(end.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).AddDays(1));

    /// <summary>
    /// Розділ <c>groups</c>: проведені заходи (дата — день початку за Києвом) з учасниками «був» підприємств області. Підприємство з
    /// унікальними учасниками менше порогу (чи з підперіодом, що виводиться відніманням) або без учасників показується однаковим прихованим рядком; види — клітинки з додатковим
    /// приховуванням. Заходи без списку (лише <c>held_count</c>) у розріз за підприємством не потрапляють.
    /// </summary>
    public static List<EnterpriseGroupStatsDto> GroupStats(
        IReadOnlyCollection<EnterpriseInfo> visible, List<GroupStatRow> rows, string period, DateOnly start, int min)
    {
        var result = new List<EnterpriseGroupStatsDto>();
        foreach (var e in visible.OrderBy(e => e.Name))
        {
            var mine = rows.Where(r => r.EnterpriseId == e.Id).ToList();
            var check = new SmallCellSuppression<GroupStatRow>(period, start, min, r => r.ClientId, r => r.HeldOn);
            // Як у консультаціях: «нікого» й «мало» дають однаковий прихований рядок — відсутність рядка не відрізняється від малої групи.
            if (mine.Count == 0 || check.Hidden(mine)) { result.Add(new(e.Id, e.Name, true, "< порогу", null, null, null)); continue; }
            var cells = check.Cells(mine, r => r.Kind);
            var byKind = cells.ToDictionary(c => c.Key, c => c.Value.Suppressed
                ? new GroupKindStatDto(null, null, true)
                : new GroupKindStatDto(mine.Where(r => r.Kind == c.Key).Select(r => r.EventId).Distinct().Count(),
                    mine.Where(r => r.Kind == c.Key).Select(r => r.ClientId).Distinct().Count(), false));
            result.Add(new(e.Id, e.Name, false, null, mine.Select(r => r.EventId).Distinct().Count(), mine.Select(r => r.ClientId).Distinct().Count(), byKind));
        }
        return result;
    }

    /// <summary>
    /// Середні оцінки за видом. Агрегат усієї служби (без підприємства), тому лише для області без обмежень. Кожен захід входить лише з
    /// ≥ порогу відповідей: віднімання періодів чи видів дає суму заходів, кожен з яких уже не мала група.
    /// </summary>
    public async Task<Dictionary<string, GroupFeedbackStatDto>> FeedbackStats(DateOnly start, DateOnly end, int min, Guid? hostId, CancellationToken ct)
    {
        var (lo, hi) = Window(start, end);
        var events = (await db.GroupEvents.AsNoTracking()
                .Where(e => e.Status == GroupStatuses.Held && e.FeedbackClosedAt != null && e.FeedbackCount >= min && e.FeedbackAvg != null
                            && e.StartsAt >= lo && e.StartsAt < hi && (hostId == null || e.HostStaffId == hostId))
                .Select(e => new { e.Kind, e.StartsAt, e.FeedbackCount, Avg = e.FeedbackAvg!.Value }).ToListAsync(ct))
            .Where(e => BookingRules.KyivDate(e.StartsAt) >= start && BookingRules.KyivDate(e.StartsAt) < end).ToList();
        return events.GroupBy(e => e.Kind).ToDictionary(k => k.Key, k =>
        {
            var responses = k.Sum(e => e.FeedbackCount);
            return responses < min
                ? new GroupFeedbackStatDto(null, null, null, true)
                : new GroupFeedbackStatDto(k.Count(), responses, Math.Round(k.Sum(e => e.Avg * e.FeedbackCount) / responses, 2), false);
        });
    }

    public async Task<bool> Unrestricted(CancellationToken ct) => (await scope.DepartmentIds(PsychologyModule.StatsRead, ct)).Unrestricted;

    private static Dictionary<string, StatCell> Cells(SmallCellSuppression<StatRow> check, IReadOnlyCollection<StatRow> rows, Func<StatRow, string> key) =>
        check.Cells(rows, key).ToDictionary(c => c.Key, c => StatCell.From(c.Value));

    private static EnterpriseStatsDto Hidden(EnterpriseInfo e) =>
        new(e.Id, e.Name, true, "< порогу", null, null, null, null, null, null);

    /// <summary>
    /// Підприємство видиме, якщо область охоплює всі його підрозділи (<c>Enterprise</c>/<c>All</c>): агрегат стосується підприємства
    /// цілком, тож часткова область (піддерево) не дає права на цифри всього підприємства.
    /// </summary>
    public async Task<List<EnterpriseInfo>> VisibleEnterprises(CancellationToken ct)
    {
        var departments = await scope.DepartmentIds(PsychologyModule.StatsRead, ct);
        var all = await org.ListEnterprises(ct);
        if (departments.Unrestricted) return all.ToList();
        return all.Where(e => e.DepartmentIds.Count > 0 && e.DepartmentIds.All(departments.DepartmentIds.Contains)).ToList();
    }
}

public sealed record GroupStatRow(Guid EnterpriseId, Guid ClientId, Guid EventId, string Kind, DateOnly HeldOn);

public sealed record StatRow(Guid EnterpriseId, Guid ClientId, DateOnly HeldOn, string VisitType, string Format, string Category, string? TopicCode, Guid ConsultationId,
    Guid StaffId = default, string? VeteranStage = null, int? DurationMin = null);
