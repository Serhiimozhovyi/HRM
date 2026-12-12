using System.Text;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Psychology.Domain;
using Hrm.Modules.Psychology.Infrastructure;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Psychology.Application;

/// <summary>Кандидат поза воронкою HRM. <c>BirthDate</c> не зберігається ніде — лише вхід HMAC історії кандидата.</summary>
public sealed record ManualCandidateRequest(
    [property: Sensitive] string? FullName, DateOnly? BirthDate, [property: Sensitive] string? Enterprise, [property: Sensitive] string? Department, [property: Sensitive] string? Vacancy, [property: Sensitive] string? Recruiter, Guid? EnterpriseId = null)
{
    // ToString записів не друкує ПІБ і тексти (логи, винятки).
    private bool PrintMembers(StringBuilder builder) => false;
}

/// <summary>Згода кандидата, яку фіксує психолог: <c>psychologist_written</c> чи <c>psychologist_oral</c> (Q-197).</summary>
public sealed record PsychCandidateConsentRequest(string? Source);

/// <summary>Нова картка: рівно одне з <c>applicationId</c> (заявка на етапі «Перевірка психолога») і <c>manualCandidate</c>.</summary>
public sealed record CreatePsychAssessmentRequest(
    Guid? ApplicationId, ManualCandidateRequest? ManualCandidate, string? ActivityType, DateOnly? HeldOn, PsychCandidateConsentRequest? Consent);

/// <summary>
/// Часткова зміна чернетки: null у <c>activityType</c>, <c>heldOn</c> і <c>conclusion</c> лишає збережене значення. Прибрати висновок —
/// <c>clearConclusion = true</c> (разом із <c>conclusion</c> — 422 validation).
/// </summary>
public sealed record UpdatePsychAssessmentRequest(string? ActivityType, DateOnly? HeldOn, string? Conclusion, uint Version, bool ClearConclusion = false);

/// <summary>Коментар (лише для психолога) і рекомендації для адаптації; null — очистити поле. Лише чернетка.</summary>
public sealed record UpdatePsychAssessmentCommentRequest([property: Sensitive] string? Comment, [property: Sensitive] string? AdaptationNotes, uint Version)
{
    // ToString записів не друкує ПІБ і тексти (логи, винятки).
    private bool PrintMembers(StringBuilder builder) => false;
}

/// <summary>Зміна переданого висновку: причина ≥ 10 символів іде в журнал доступу; <c>adaptationNotes</c> = null лишає рекомендації без змін.</summary>
public sealed record AmendPsychAssessmentRequest(string? Conclusion, [property: Sensitive] string? AdaptationNotes, [property: Sensitive] string? Reason, uint Version)
{
    // ToString записів не друкує ПІБ і тексти (логи, винятки).
    private bool PrintMembers(StringBuilder builder) => false;
}

/// <summary>Дія над карткою з версією рядка (<c>xmin</c>).</summary>
public sealed record PsychAssessmentVersionRequest(uint Version);

/// <summary>Читання коментаря: причина обов'язкова лише головному для чужої картки; передається в тілі, не в URL.</summary>
public sealed record ReadPsychAssessmentCommentRequest([property: Sensitive] string? Reason)
{
    // ToString записів не друкує ПІБ і тексти (логи, винятки).
    private bool PrintMembers(StringBuilder builder) => false;
}

/// <summary>
/// Картка в рядку черги: id, вид, стан і код (без висновку). Із тоглом <c>psych.names-on-demand</c> <c>id</c> і <c>code</c> є лише для карток,
/// які викликач може відкрити по імені (власні; головному — усі), для інших — null: інакше черга з ПІБ зв'язала б кандидата з карткою.
/// </summary>
public sealed record PsychAssessmentRefDto(Guid? Id, long? Code, string ActivityType, string Status);

/// <summary>
/// Рядок черги (заявка на етапі <c>psych_check</c>) наживо з Recruiting, без копії в <c>psych</c>. Без ПІБ кандидата й рекрутера (F-701):
/// рядок до створення картки ідентифікує умовний код <c>QueueCode</c> (<c>PD-XXXXXXXX</c>, HMAC з окремим призначенням, стабільний).
/// Підрозділ загрублено до підприємства. Із тоглом <c>psych.names-on-demand</c> вакансія й підприємство — null.
/// <c>ApplicationId</c> лишається: його приймає створення картки (TDD, «Рішення F-701»).
/// <c>Assessments</c> — картки служби за цією заявкою (щонайбільше діагностика й співбесіда).
/// </summary>
public sealed record PsychAssessmentQueueItemDto(
    Guid ApplicationId, string QueueCode, string? VacancyTitle, string? EnterpriseName,
    DateTimeOffset StageEnteredAt, int DaysOnStage, DateTimeOffset? SlaDueAt, bool IsOverdue, IReadOnlyList<PsychAssessmentRefDto> Assessments)
{
    // ToString записів не друкує ПІБ і тексти (логи, винятки).
    private bool PrintMembers(StringBuilder builder) => false;
}

/// <summary>ПІБ кандидата й знімок картки (окремий запит із тоглом <c>psych.names-on-demand</c>).</summary>
public sealed record PsychAssessmentCandidateDto([property: Sensitive] string FullName, [property: Sensitive] string? Enterprise, [property: Sensitive] string? Department, [property: Sensitive] string? Vacancy, [property: Sensitive] string? Recruiter, string Source)
{
    // ToString записів не друкує ПІБ і тексти (логи, винятки).
    private bool PrintMembers(StringBuilder builder) => false;
}

public sealed record PsychAssessmentConsentDto(int Version, DateTimeOffset At, string Source);

/// <summary>
/// Картка кандидата без коментаря й рекомендацій. <c>Candidate</c> — лише автору й головному (F-701) і null із тоглом
/// <c>psych.names-on-demand</c> (є <c>Code</c>).
/// <c>FromRecruiting</c> — картку створено із заявки (висновок може вийти в карту найму), інакше ручна. <c>AdaptationNotesShared</c> — рекомендації
/// для адаптації виходять у карту найму разом із висновком (тогл <c>psych.assessments.adaptation-notes</c> і картка із заявки).
/// </summary>
public sealed record PsychAssessmentDto(
    Guid Id, long Code, bool FromRecruiting, PsychAssessmentCandidateDto? Candidate, Guid? EnterpriseId, string ActivityType, DateOnly HeldOn,
    Guid StaffId, string StaffName, bool IsMine, PsychAssessmentConsentDto Consent, string? Conclusion, string Status, DateTimeOffset? FinalizedAt,
    int Revision, DateTimeOffset? AmendedAt, bool HasComment, bool HasAdaptationNotes, DateTimeOffset? ResponsibilityAt, int? ResponsibilityRevision,
    bool ResponsibilityCurrent, uint Version, bool AdaptationNotesShared = false)
{
    // ToString записів не друкує ПІБ і тексти (логи, винятки).
    private bool PrintMembers(StringBuilder builder) => false;
}

/// <summary>
/// Рядок переліку карток служби без ПІБ кандидата (F-701): кандидата ідентифікує <c>Code</c>. Вакансія й підрозділ — із знімка картки,
/// лише коли тогл <c>psych.names-on-demand</c> вимкнено.
/// </summary>
public sealed record PsychAssessmentListItemDto(
    Guid Id, long Code, string ActivityType, DateOnly HeldOn, Guid StaffId, string StaffName, bool IsMine, string? Conclusion, string Status,
    int Revision, string? VacancyTitle, string? DepartmentName)
{
    // ToString записів не друкує ПІБ і тексти (логи, винятки).
    private bool PrintMembers(StringBuilder builder) => false;
}

public sealed record PsychAssessmentPageDto(IReadOnlyList<PsychAssessmentListItemDto> Items, string? NextCursor);

public sealed record PsychAssessmentCommentDto([property: Sensitive] string? Comment, [property: Sensitive] string? AdaptationNotes)
{
    // ToString записів не друкує ПІБ і тексти (логи, винятки).
    private bool PrintMembers(StringBuilder builder) => false;
}

/// <summary>Інша картка того самого кандидата: дата, вид, висновок, стан — без коментарів.</summary>
public sealed record PsychAssessmentHistoryItemDto(Guid Id, long Code, DateOnly HeldOn, string ActivityType, string? Conclusion, string Status);

/// <summary>Лічильники головної психолога: заявки в черзі без картки, власні чернетки, власні передані цього місяця (за Києвом).</summary>
public sealed record PsychAssessmentCountsDto(int Awaiting, int MyDrafts, int FinalizedThisMonth);

/// <summary>
/// Картки психодіагностики й співбесід кандидатів (БВ-4, TDD «Психологія, зріз 2», PR 1). Черга читається наживо з Recruiting
/// (<see cref="IPsychCheckDirectory"/>), у <c>psych</c> лежать лише картки служби. Кожен перегляд, список, зміна, передача, зміна висновку
/// й видалення — у <c>psych.access_log</c>; читання — до розшифрування (fail-closed, 503 <c>access_log_unavailable</c>).
/// </summary>
public sealed class AssessmentService(
    PsychDbContext db, PsychGate gate, PsychCrypto crypto, PsychAccessLogger log, PsychSettings settings, IPsychCheckDirectory recruiting,
    IAccessDirectory access, IEmployeeDirectory org, IFeatureToggles toggles, TimeProvider time)
{
    public const string Table = "assessment";
    public const string SourceRecruiting = "recruiting";
    public const string SourceManual = "manual";
    public const int MinReasonLength = 10;
    public const int MaxTextLength = 20000;
    public const int PageSize = 50;

    // ---- Черга ----

    public async Task<IReadOnlyList<PsychAssessmentQueueItemDto>> Queue(CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var rows = await recruiting.ListAtStage(RecruitingStages.PsychCheck, await settings.QueueMax(ct), ct);
        var hashes = rows.ToDictionary(r => r.ApplicationId, r => crypto.ApplicationHash(r.ApplicationId));
        var cards = await CardsByApplication(hashes.Values, ct);
        var hide = await NamesOnDemand(ct);
        // Fail-closed: до відповіді — рядок list з id показаних карток (id заявок у журнал не пишуться: це дані Recruiting).
        await log.Write(me.Kind, AccessActions.List, AccessEntityTypes.AssessmentQueue, cards.Values.SelectMany(c => c).Select(c => c.Id), ct);
        IReadOnlyList<EnterpriseInfo> enterprises = hide ? [] : await org.ListEnterprises(ct);
        string? EnterpriseOf(Guid departmentId) => enterprises.FirstOrDefault(e => e.DepartmentIds.Contains(departmentId))?.Name;
        var now = time.GetUtcNow();
        var today = BookingRules.KyivDate(now);
        return rows.Select(r => new PsychAssessmentQueueItemDto(
            r.ApplicationId, crypto.QueueCode(r.ApplicationId), hide ? null : r.VacancyTitle, hide ? null : EnterpriseOf(r.DepartmentId),
            r.StageEnteredAt, today.DayNumber - BookingRules.KyivDate(r.StageEnteredAt).DayNumber, r.SlaDueAt, r.SlaDueAt is { } due && due < now,
            cards.TryGetValue(hashes[r.ApplicationId], out var mine)
                ? mine.OrderBy(c => c.ActivityType).Select(c => !hide || c.StaffId == me.Id || me.IsLead
                    ? new PsychAssessmentRefDto(c.Id, c.Code, c.ActivityType, c.Status)
                    : new PsychAssessmentRefDto(null, null, c.ActivityType, c.Status)).ToList()
                : [])).ToList();
    }

    private sealed record CardRef(Guid Id, long Code, string ActivityType, string Status, Guid StaffId, string ApplicationHash);

    private async Task<Dictionary<string, List<CardRef>>> CardsByApplication(IEnumerable<string> hashes, CancellationToken ct)
    {
        var list = hashes.Distinct().ToList();
        var rows = await db.Assessments.AsNoTracking().Where(a => a.ApplicationHash != null && list.Contains(a.ApplicationHash))
            .Select(a => new CardRef(a.Id, a.Code, a.ActivityType, a.Status, a.StaffId, a.ApplicationHash!)).ToListAsync(ct);
        return rows.GroupBy(r => r.ApplicationHash).ToDictionary(g => g.Key, g => g.ToList());
    }

    /// <summary>Лічильники головної; null, коли тогл <c>psych.assessments</c> вимкнено.</summary>
    public async Task<PsychAssessmentCountsDto?> Counts(Staff me, CancellationToken ct)
    {
        if (!await toggles.IsEnabled(PsychologyModule.Assessments.Key, ct)) return null;
        var rows = await recruiting.ListAtStage(RecruitingStages.PsychCheck, await settings.QueueMax(ct), ct);
        var hashes = rows.Select(r => crypto.ApplicationHash(r.ApplicationId)).ToList();
        var withCard = await db.Assessments.AsNoTracking().Where(a => a.ApplicationHash != null && hashes.Contains(a.ApplicationHash))
            .Select(a => a.ApplicationHash!).Distinct().CountAsync(ct);
        var now = time.GetUtcNow();
        var today = BookingRules.KyivDate(now);
        var monthStart = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(new DateOnly(today.Year, today.Month, 1).ToDateTime(TimeOnly.MinValue), BookingRules.Kyiv), TimeSpan.Zero);
        var drafts = await db.Assessments.AsNoTracking().CountAsync(a => a.StaffId == me.Id && a.Status == AssessmentStatuses.Draft, ct);
        var finalized = await db.Assessments.AsNoTracking().CountAsync(a => a.StaffId == me.Id && a.FinalizedAt != null && a.FinalizedAt >= monthStart, ct);
        return new PsychAssessmentCountsDto(hashes.Count - withCard, drafts, finalized);
    }

    // ---- Створення ----

    public async Task<PsychAssessmentDto> Create(CreatePsychAssessmentRequest request, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        if ((request.ApplicationId is null) == (request.ManualCandidate is null))
            throw PsychErrors.Invalid("Вкажіть рівно одне з: applicationId, manualCandidate.");
        if (!ActivityTypes.IsValid(request.ActivityType)) throw PsychErrors.Invalid("Вид активності: diagnostics або interview.");
        var heldOn = request.HeldOn ?? throw PsychErrors.Invalid("Вкажіть дату проведення.");
        await EnsureHeldOn(heldOn, ct);
        if (!CandidateConsentSources.IsValid(request.Consent?.Source))
            throw new AppException("consent_required", "Зафіксуйте згоду кандидата (письмову чи усну) перед створенням картки.");
        var activity = request.ActivityType!;
        var consentVersion = await settings.CandidateConsentVersion(ct);
        var now = time.GetUtcNow();

        Assessment card;
        string name;
        AssessmentIdentity identity;
        AssessmentSnapshot snapshot;
        if (request.ApplicationId is { } applicationId)
        {
            var application = await recruiting.Get(applicationId, ct) ?? throw PsychErrors.NotFound();
            // Лише заявка, що є чи була на етапі «Перевірка психолога»: інакше будь-який психолог читав би ПІБ і знімок будь-якої заявки
            // Recruiting. Відповідь без даних заявки.
            if (!application.ReachedPsychCheck)
                throw new AppException("application_not_in_psych_check", "Заявка не проходила етап «Перевірка психолога»: картку створити не можна.");
            if (application.Status is ApplicationStatuses.Rejected or ApplicationStatuses.Withdrawn)
                throw new AppException("application_closed", "Заявку кандидата закрито: картку створити не можна.");
            var hash = crypto.ApplicationHash(applicationId);
            await EnsureNoDuplicate(hash, activity, ct);
            var enterprise = (await org.ListEnterprises(ct)).FirstOrDefault(e => e.DepartmentIds.Contains(application.DepartmentId));
            var recruiter = application.RecruiterId is { } rid ? (await UserNames([rid], ct)).GetValueOrDefault(rid) : null;
            card = new Assessment(hash, crypto.CandidateHash(application.CandidateId), enterprise?.Id, activity, me.Id, heldOn, consentVersion, now, request.Consent!.Source!);
            name = application.CandidateFullName;
            identity = new AssessmentIdentity(application.ApplicationId, application.CandidateId, application.VacancyId);
            snapshot = new AssessmentSnapshot(enterprise?.Name, application.DepartmentName, application.VacancyTitle, recruiter, SourceRecruiting);
        }
        else
        {
            var manual = request.ManualCandidate!;
            name = manual.FullName?.Trim() ?? "";
            if (name.Length is 0 or > 300) throw PsychErrors.Invalid("Вкажіть ПІБ кандидата (до 300 символів).");
            if (manual.BirthDate is { } born && born > BookingRules.KyivDate(now)) throw PsychErrors.Invalid("Дата народження не може бути в майбутньому.");
            foreach (var text in new[] { manual.Enterprise, manual.Department, manual.Vacancy, manual.Recruiter })
                if (text is { Length: > 300 }) throw PsychErrors.Invalid("Підприємство, підрозділ, вакансія й рекрутер — до 300 символів.");
            card = new Assessment(null, crypto.ManualCandidateHash(name, manual.BirthDate), manual.EnterpriseId, activity, me.Id, heldOn, consentVersion, now,
                request.Consent!.Source!);
            identity = new AssessmentIdentity(null, null, null);
            snapshot = new AssessmentSnapshot(manual.Enterprise, manual.Department, manual.Vacancy, manual.Recruiter, SourceManual);
        }
        card.SetProtected(
            crypto.ProtectJson(Table, card.Id, "identity", identity),
            crypto.Protect(Table, card.Id, "candidate_name", name),
            crypto.ProtectJson(Table, card.Id, "snapshot", snapshot));
        db.Assessments.Add(card);
        log.Add(me.Kind, AccessActions.Create, AccessEntityTypes.Assessment, [card.Id]);
        try { await db.SaveChangesAsync(ct); }
        catch (Exception ex) when (PsychErrors.IsUnique(ex, PsychDbContext.AssessmentApplicationIndex))
        {
            // Дві одночасні спроби створити картку того самого виду: друга бачить першу.
            db.ChangeTracker.Clear();
            await EnsureNoDuplicate(card.ApplicationHash!, activity, ct);
            throw;
        }
        return await ToDto(card, me, ct);
    }

    private async Task EnsureNoDuplicate(string applicationHash, string activity, CancellationToken ct)
    {
        if (await db.Assessments.AsNoTracking().Where(a => a.ApplicationHash == applicationHash && a.ActivityType == activity)
                .Select(a => (Guid?)a.Id).FirstOrDefaultAsync(ct) is { } existing)
            throw new AppException("assessment_exists", "Картку цього виду для заявки вже створено.", StatusCodes.Status409Conflict,
                new Dictionary<string, object?> { ["assessmentId"] = existing });
    }

    /// <summary>
    /// Дата не в майбутньому за Києвом (від неї рахується ретенція, тож майбутня дата продовжила б зберігання поза строк) і не старша за строк
    /// ретенції <c>psych.retention.years</c> (таку картку нічна джоба видалила б одразу).
    /// </summary>
    private async Task EnsureHeldOn(DateOnly heldOn, CancellationToken ct)
    {
        var today = BookingRules.KyivDate(time.GetUtcNow());
        if (heldOn > today)
            throw new AppException("held_on_in_future", "Дата проведення не може бути в майбутньому.");
        var years = await settings.Years(ct);
        if (heldOn < today.AddYears(-years))
            throw new AppException("held_on_too_old", $"Дата проведення старша за строк зберігання ({years} р.).");
    }

    // ---- Читання ----

    public async Task<PsychAssessmentDto> Get(Guid id, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var card = await db.Assessments.FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw PsychErrors.NotFound();
        // Fail-closed: журнал зберігається до розшифрування ПІБ і знімка.
        await log.Write(me.Kind, AccessActions.View, AccessEntityTypes.Assessment, [id], ct);
        return await ToDto(card, me, ct);
    }

    public async Task<PsychAssessmentPageDto> List(
        DateOnly? from, DateOnly? to, string? status, string? conclusion, string? activityType, Guid? staffId, string? cursor, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var query = db.Assessments.AsNoTracking().AsQueryable();
        if (from is { } f) query = query.Where(a => a.HeldOn >= f);
        if (to is { } t) query = query.Where(a => a.HeldOn <= t);
        if (status is not null) query = query.Where(a => a.Status == status);
        if (conclusion is not null) query = query.Where(a => a.Conclusion == conclusion);
        if (activityType is not null) query = query.Where(a => a.ActivityType == activityType);
        if (staffId is { } s) query = query.Where(a => a.StaffId == s);
        if (cursor is not null)
        {
            var (heldOn, lastId) = ParseCursor(cursor);
            query = query.Where(a => a.HeldOn < heldOn || (a.HeldOn == heldOn && a.Id.CompareTo(lastId) < 0));
        }
        var rows = await query.OrderByDescending(a => a.HeldOn).ThenByDescending(a => a.Id).Take(PageSize + 1).ToListAsync(ct);
        var next = rows.Count > PageSize ? Cursor(rows[PageSize - 1]) : null;
        if (rows.Count > PageSize) rows.RemoveAt(PageSize);
        // Fail-closed: журнал зберігається до розшифрування імен кандидатів.
        if (rows.Count > 0) await log.Write(me.Kind, AccessActions.List, AccessEntityTypes.Assessment, rows.Select(r => r.Id), ct);
        var hide = await NamesOnDemand(ct);
        var staffNames = await StaffNames(rows.Select(r => r.StaffId), ct);
        return new PsychAssessmentPageDto(rows.Select(r =>
        {
            var candidate = hide ? null : Candidate(r);
            return new PsychAssessmentListItemDto(r.Id, r.Code, r.ActivityType, r.HeldOn, r.StaffId, staffNames.GetValueOrDefault(r.StaffId, ""),
                r.StaffId == me.Id, r.Conclusion, r.Status, r.Revision, candidate?.Vacancy, candidate?.Department);
        }).ToList(), next);
    }

    private static string Cursor(Assessment a) => Convert.ToBase64String(Encoding.UTF8.GetBytes($"{a.HeldOn:yyyy-MM-dd}|{a.Id:D}"));

    private static (DateOnly HeldOn, Guid Id) ParseCursor(string cursor)
    {
        try
        {
            var parts = Encoding.UTF8.GetString(Convert.FromBase64String(cursor)).Split('|');
            return (DateOnly.ParseExact(parts[0], "yyyy-MM-dd"), Guid.Parse(parts[1]));
        }
        catch (Exception ex) when (ex is FormatException or IndexOutOfRangeException)
        {
            throw PsychErrors.Invalid("Некоректний курсор.");
        }
    }

    /// <summary>Інші картки того самого кандидата (той самий <c>candidate_hash</c>): без коментарів. Рядок list до відповіді.</summary>
    public async Task<IReadOnlyList<PsychAssessmentHistoryItemDto>> History(Guid id, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var card = await db.Assessments.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw PsychErrors.NotFound();
        var rows = card.CandidateHash is { } hash
            ? await db.Assessments.AsNoTracking().Where(a => a.CandidateHash == hash && a.Id != id).OrderByDescending(a => a.HeldOn).Take(200).ToListAsync(ct)
            : [];
        await log.Write(me.Kind, AccessActions.List, AccessEntityTypes.Assessment, rows.Select(r => r.Id).Prepend(id), ct);
        return rows.Select(r => new PsychAssessmentHistoryItemDto(r.Id, r.Code, r.HeldOn, r.ActivityType, r.Conclusion, r.Status)).ToList();
    }

    /// <summary>ПІБ і знімок окремим запитом (тогл <c>psych.names-on-demand</c>): автор і головний; рядок view_name до розшифрування.</summary>
    public async Task<PsychAssessmentCandidateDto> ReadCandidate(Guid id, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var card = await db.Assessments.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw PsychErrors.NotFound();
        EnsureAuthorOrLead(card, me);
        await log.Write(me.Kind, AccessActions.ViewName, AccessEntityTypes.Assessment, [id], ct);
        return Candidate(card);
    }

    public async Task<PsychAssessmentCommentDto> ReadComment(Guid id, string? reason, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var card = await db.Assessments.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw PsychErrors.NotFound();
        string? loggedReason = null;
        if (card.StaffId != me.Id)
        {
            // Коментар і рекомендації чужої картки — лише головному й лише з причиною (≥ 10 символів), яка йде в журнал.
            if (!me.IsLead) throw PsychErrors.NotFound();
            loggedReason = RequireReason(reason, "Вкажіть причину перегляду");
        }
        await log.Write(me.Kind, AccessActions.ViewNotes, AccessEntityTypes.Assessment, [id], ct, loggedReason);
        return new PsychAssessmentCommentDto(
            crypto.UnprotectOrNull(Table, card.Id, "comment", card.CommentProtected),
            crypto.UnprotectOrNull(Table, card.Id, "adaptation_notes", card.AdaptationNotesProtected));
    }

    // ---- Зміни ----

    public async Task<PsychAssessmentDto> Update(Guid id, UpdatePsychAssessmentRequest request, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var card = await Editable(id, me, request.Version, ct);
        var activity = request.ActivityType ?? card.ActivityType;
        if (!ActivityTypes.IsValid(activity)) throw PsychErrors.Invalid("Вид активності: diagnostics або interview.");
        if (request.Conclusion is not null && request.ClearConclusion)
            throw PsychErrors.Invalid("Вкажіть або conclusion, або clearConclusion.");
        if (request.Conclusion is not null && !AssessmentConclusions.IsValid(request.Conclusion))
            throw PsychErrors.Invalid("Висновок: recommended, conditional або not_recommended.");
        var heldOn = request.HeldOn ?? card.HeldOn;
        if (heldOn != card.HeldOn) await EnsureHeldOn(heldOn, ct);
        if (activity != card.ActivityType && card.ApplicationHash is { } hash) await EnsureNoDuplicate(hash, activity, ct);
        card.UpdateMeta(activity, heldOn, request.ClearConclusion ? null : request.Conclusion ?? card.Conclusion);
        log.Add(me.Kind, AccessActions.Update, AccessEntityTypes.Assessment, [id]);
        try { await db.SaveChangesAsync(ct); }
        catch (Exception ex) when (PsychErrors.IsUnique(ex, PsychDbContext.AssessmentApplicationIndex))
        {
            throw new AppException("assessment_exists", "Картку цього виду для заявки вже створено.", StatusCodes.Status409Conflict);
        }
        return await ToDto(card, me, ct);
    }

    public async Task<PsychAssessmentDto> UpdateComment(Guid id, UpdatePsychAssessmentCommentRequest request, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var card = await Editable(id, me, request.Version, ct);
        if (request.Comment is { Length: > MaxTextLength } || request.AdaptationNotes is { Length: > MaxTextLength })
            throw PsychErrors.Invalid($"Коментар і рекомендації — до {MaxTextLength} символів.");
        card.SetComment(
            crypto.ProtectOrNull(Table, card.Id, "comment", request.Comment),
            crypto.ProtectOrNull(Table, card.Id, "adaptation_notes", request.AdaptationNotes));
        log.Add(me.Kind, AccessActions.Update, AccessEntityTypes.Assessment, [id]);
        await db.SaveChangesAsync(ct);
        return await ToDto(card, me, ct);
    }

    public async Task<PsychAssessmentDto> Finalize(Guid id, uint version, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var card = await Editable(id, me, version, ct);
        card.Finalize(time.GetUtcNow());
        log.Add(me.Kind, AccessActions.Finalize, AccessEntityTypes.Assessment, [id]);
        await db.SaveChangesAsync(ct);
        return await ToDto(card, me, ct);
    }

    public async Task<PsychAssessmentDto> Amend(Guid id, AmendPsychAssessmentRequest request, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var card = await db.Assessments.FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw PsychErrors.NotFound();
        EnsureAuthorOrLead(card, me);
        if (!AssessmentConclusions.IsValid(request.Conclusion)) throw PsychErrors.Invalid("Висновок: recommended, conditional або not_recommended.");
        if (request.AdaptationNotes is { Length: > MaxTextLength }) throw PsychErrors.Invalid($"Рекомендації — до {MaxTextLength} символів.");
        var reason = RequireReason(request.Reason, "Вкажіть причину зміни висновку");
        db.Entry(card).Property<uint>("xmin").OriginalValue = request.Version;
        // Редакція без змін (той самий висновок, рекомендації не передано чи вони ті самі) — 422 nothing_changed без нової редакції:
        // інакше «порожня» редакція скасувала б прийняту керівником відповідальність.
        var notesChanged = request.AdaptationNotes is not null
                           && NullIfEmpty(request.AdaptationNotes) != crypto.UnprotectOrNull(Table, card.Id, "adaptation_notes", card.AdaptationNotesProtected);
        if (card.IsFinal && request.Conclusion == card.Conclusion && !notesChanged)
            throw new AppException("nothing_changed", "Висновок і рекомендації не змінено: нова редакція не потрібна.");
        card.Amend(request.Conclusion!,
            request.AdaptationNotes is null ? null : crypto.ProtectOrNull(Table, card.Id, "adaptation_notes", request.AdaptationNotes) ?? "",
            time.GetUtcNow());
        log.Add(me.Kind, AccessActions.Amend, AccessEntityTypes.Assessment, [id], reason);
        await db.SaveChangesAsync(ct);
        return await ToDto(card, me, ct);
    }

    public async Task Delete(Guid id, uint version, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var card = await Editable(id, me, version, ct);
        db.Assessments.Remove(card);
        log.Add(me.Kind, AccessActions.Delete, AccessEntityTypes.Assessment, [id]);
        await db.SaveChangesAsync(ct);
    }

    // ---- Допоміжне ----

    private async Task<Assessment> Editable(Guid id, Staff me, uint version, CancellationToken ct)
    {
        var card = await db.Assessments.FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw PsychErrors.NotFound();
        EnsureAuthorOrLead(card, me);
        card.EnsureDraft();
        db.Entry(card).Property<uint>("xmin").OriginalValue = version;
        return card;
    }

    /// <summary>Змінювати картку, читати її ПІБ за запитом і передавати висновок — автор і головний; іншим — той самий 404.</summary>
    private static void EnsureAuthorOrLead(Assessment card, Staff me)
    {
        if (card.StaffId != me.Id && !me.IsLead) throw PsychErrors.NotFound();
    }

    private static string RequireReason(string? reason, string message)
    {
        var trimmed = reason?.Trim();
        if (trimmed is null || trimmed.Length < MinReasonLength)
            throw new AppException("reason_required", $"{message} (щонайменше {MinReasonLength} символів).");
        if (trimmed.Length > 1000) throw PsychErrors.Invalid("Причина — до 1000 символів.");
        return trimmed;
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;

    private Task<bool> NamesOnDemand(CancellationToken ct) => toggles.IsEnabled(PsychologyModule.NamesOnDemand.Key, ct);

    private PsychAssessmentCandidateDto Candidate(Assessment a)
    {
        var snapshot = crypto.UnprotectJson<AssessmentSnapshot>(Table, a.Id, "snapshot", a.SnapshotProtected)
                       ?? new AssessmentSnapshot(null, null, null, null, SourceManual);
        return new PsychAssessmentCandidateDto(crypto.Unprotect(Table, a.Id, "candidate_name", a.CandidateNameProtected),
            snapshot.Enterprise, snapshot.Department, snapshot.Vacancy, snapshot.Recruiter, snapshot.Source);
    }

    /// <summary>DTO картки; викликає лише той, хто вже записав журнал (перегляд) чи дію (зміна) в цьому запиті.</summary>
    private async Task<PsychAssessmentDto> ToDto(Assessment a, Staff me, CancellationToken ct)
    {
        var staffName = await db.Staff.AsNoTracking().Where(s => s.Id == a.StaffId).Select(s => s.DisplayName).FirstAsync(ct);
        // F-701: ПІБ і знімок (з рекрутером) — лише автору й головному; колегам служби картка без кандидата (є Code).
        var showCandidate = (a.StaffId == me.Id || me.IsLead) && !await NamesOnDemand(ct);
        return new PsychAssessmentDto(a.Id, a.Code, !a.IsManual, showCandidate ? Candidate(a) : null, a.EnterpriseId, a.ActivityType, a.HeldOn,
            a.StaffId, staffName, a.StaffId == me.Id, new PsychAssessmentConsentDto(a.ConsentVersion, a.ConsentAt, a.ConsentSource), a.Conclusion,
            a.Status, a.FinalizedAt, a.Revision, a.AmendedAt, a.CommentProtected is not null, a.AdaptationNotesProtected is not null,
            a.ResponsibilityAt, a.ResponsibilityRevision, a.ResponsibilityCurrent, db.Entry(a).Property<uint>("xmin").CurrentValue,
            !a.IsManual && await toggles.IsEnabled(PsychologyModule.AdaptationNotes.Key, ct));
    }

    private async Task<Dictionary<Guid, string>> UserNames(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        if (list.Count == 0) return [];
        return (await access.GetUsers(list, ct)).ToDictionary(u => u.UserId, u => u.Name);
    }

    private Task<Dictionary<Guid, string>> StaffNames(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return db.Staff.AsNoTracking().Where(s => list.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.DisplayName, ct);
    }
}
