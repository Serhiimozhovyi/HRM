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

/// <summary>
/// Нова картка: рівно одне з <c>applicationId</c> (заявка на етапі «Перевірка психолога») і <c>manualCandidate</c>. Якщо картка заявки вже є
/// без процедури цього виду, процедура додається до неї (Q-313: одна картка на заявку).
/// </summary>
public sealed record CreatePsychAssessmentRequest(
    Guid? ApplicationId, ManualCandidateRequest? ManualCandidate, string? ActivityType, DateOnly? HeldOn, PsychCandidateConsentRequest? Consent);

/// <summary>Друга процедура картки (автор картки й головний): вид, якого в картці ще немає, дата й згода кандидата.</summary>
public sealed record AddPsychAssessmentProcedureRequest(string? ActivityType, DateOnly? HeldOn, PsychCandidateConsentRequest? Consent, uint Version);

/// <summary>
/// Дії над процедурою картки: <c>procedure</c> — її вид; можна не вказувати, коли процедура одна (інакше 422 <c>procedure_required</c>).
/// Часткова зміна чернетки: null у <c>activityType</c>, <c>heldOn</c> і <c>conclusion</c> лишає збережене значення. Прибрати висновок —
/// <c>clearConclusion = true</c> (разом із <c>conclusion</c> — 422 validation).
/// </summary>
public sealed record UpdatePsychAssessmentRequest(string? ActivityType, DateOnly? HeldOn, string? Conclusion, uint Version, bool ClearConclusion = false, string? Procedure = null);

/// <summary>Коментар (лише для психолога) і рекомендації для адаптації; null — очистити поле. Лише чернетка.</summary>
public sealed record UpdatePsychAssessmentCommentRequest([property: Sensitive] string? Comment, [property: Sensitive] string? AdaptationNotes, uint Version, string? Procedure = null)
{
    // ToString записів не друкує ПІБ і тексти (логи, винятки).
    private bool PrintMembers(StringBuilder builder) => false;
}

/// <summary>Зміна переданого висновку: причина ≥ 10 символів іде в журнал доступу; <c>adaptationNotes</c> = null лишає рекомендації без змін.</summary>
public sealed record AmendPsychAssessmentRequest(string? Conclusion, [property: Sensitive] string? AdaptationNotes, [property: Sensitive] string? Reason, uint Version, string? Procedure = null)
{
    // ToString записів не друкує ПІБ і тексти (логи, винятки).
    private bool PrintMembers(StringBuilder builder) => false;
}

/// <summary>Дія над карткою з версією рядка (<c>xmin</c>).</summary>
public sealed record PsychAssessmentVersionRequest(uint Version, string? Procedure = null);

/// <summary>Читання коментаря: причина обов'язкова лише головному для чужої картки; передається в тілі, не в URL.</summary>
public sealed record ReadPsychAssessmentCommentRequest([property: Sensitive] string? Reason, string? Procedure = null)
{
    // ToString записів не друкує ПІБ і тексти (логи, винятки).
    private bool PrintMembers(StringBuilder builder) => false;
}

/// <summary>Процедура картки в переліках: вид і стан, без висновку.</summary>
public sealed record PsychAssessmentProcedureRefDto(string ActivityType, string Status);

/// <summary>
/// Картка в рядку черги: id, вид, стан і код (без висновку). Із тоглом <c>psych.names-on-demand</c> <c>id</c> і <c>code</c> є лише для карток,
/// які викликач може відкрити по імені (власні; головному — усі), для інших — null: інакше черга з ПІБ зв'язала б кандидата з карткою.
/// </summary>
public sealed record PsychAssessmentRefDto(Guid? Id, long? Code, string ActivityType, string Status, IReadOnlyList<PsychAssessmentProcedureRefDto> Procedures);

/// <summary>
/// Рядок черги (заявка на етапі <c>psych_check</c>) наживо з Recruiting, без копії в <c>psych</c>. Без ПІБ кандидата й рекрутера (F-701):
/// рядок до створення картки ідентифікує умовний код <c>QueueCode</c> (<c>PD-XXXXXXXX</c>, HMAC з окремим призначенням, стабільний).
/// Підрозділ загрублено до підприємства. Із тоглом <c>psych.names-on-demand</c> вакансія й підприємство — null.
/// <c>ApplicationId</c> лишається: його приймає створення картки (TDD, «Рішення F-701»).
/// <c>Assessments</c> — картка служби за цією заявкою (щонайбільше одна) з її процедурами.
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
/// Процедура картки без текстів. <c>IsMine</c> — процедуру веде викликач. <c>Version</c> змінюється лише зі зміною самої процедури: клієнт бачить, чи
/// конфлікт версії картки стосується того, що він редагує. У запити передається версія картки.
/// </summary>
public sealed record PsychAssessmentProcedureDto(
    string ActivityType, DateOnly HeldOn, Guid StaffId, string StaffName, bool IsMine, PsychAssessmentConsentDto Consent, string? Conclusion, string Status,
    DateTimeOffset? FinalizedAt, int Revision, DateTimeOffset? AmendedAt, bool HasComment, bool HasAdaptationNotes, uint Version);

/// <summary>
/// Картка кандидата без коментаря й рекомендацій. <c>Conclusion</c>, <c>Status</c> і <c>Revision</c> — картки в цілому (найсуворіший із
/// переданих висновків); дані кожної процедури — у <c>Procedures</c>. <c>Candidate</c> — лише авторам процедур і головному (F-701) і null із тоглом
/// <c>psych.names-on-demand</c> (є <c>Code</c>).
/// <c>FromRecruiting</c> — картку створено із заявки (висновок може вийти в карту найму), інакше ручна. <c>AdaptationNotesShared</c> — рекомендації
/// для адаптації виходять у карту найму разом із висновком (тогл <c>psych.assessments.adaptation-notes</c> і картка із заявки).
/// </summary>
public sealed record PsychAssessmentDto(
    Guid Id, long Code, bool FromRecruiting, PsychAssessmentCandidateDto? Candidate, Guid? EnterpriseId, string ActivityType, DateOnly HeldOn,
    Guid StaffId, string StaffName, bool IsMine, PsychAssessmentConsentDto Consent, string? Conclusion, string Status, DateTimeOffset? FinalizedAt,
    int Revision, DateTimeOffset? AmendedAt, bool HasComment, bool HasAdaptationNotes, DateTimeOffset? ResponsibilityAt, int? ResponsibilityRevision,
    bool ResponsibilityCurrent, uint Version, IReadOnlyList<PsychAssessmentProcedureDto> Procedures, bool AdaptationNotesShared = false)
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
    int Revision, string? VacancyTitle, string? DepartmentName, IReadOnlyList<PsychAssessmentProcedureRefDto> Procedures)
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
public sealed record PsychAssessmentHistoryItemDto(Guid Id, long Code, DateOnly HeldOn, string ActivityType, string? Conclusion, string Status,
    IReadOnlyList<PsychAssessmentProcedureRefDto> Procedures);

/// <summary>Лічильники головної психолога: заявки в черзі без картки, власні чернетки процедур, власні передані цього місяця (за Києвом).</summary>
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
                ? mine.Select(c => !hide || c.IsAuthor(me.Id) || me.IsLead
                    ? new PsychAssessmentRefDto(c.Id, c.Code, c.ActivityType, c.Status, Refs(c))
                    : new PsychAssessmentRefDto(null, null, c.ActivityType, c.Status, Refs(c))).ToList()
                : [])).ToList();
    }

    private static IReadOnlyList<PsychAssessmentProcedureRefDto> Refs(Assessment card) =>
        Ordered(card).Select(p => new PsychAssessmentProcedureRefDto(p.ActivityType, p.Status)).ToList();

    /// <summary>Процедури в сталому порядку: психодіагностика, співбесіда.</summary>
    private static IEnumerable<AssessmentProcedure> Ordered(Assessment card) => card.Procedures.OrderBy(p => p.ActivityType, StringComparer.Ordinal);

    private async Task<Dictionary<string, List<Assessment>>> CardsByApplication(IEnumerable<string> hashes, CancellationToken ct)
    {
        var list = hashes.Distinct().ToList();
        var rows = await db.Assessments.AsNoTracking().Where(a => a.ApplicationHash != null && list.Contains(a.ApplicationHash)).ToListAsync(ct);
        return rows.GroupBy(r => r.ApplicationHash!).ToDictionary(g => g.Key, g => g.ToList());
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
        var drafts = await db.AssessmentProcedures.AsNoTracking().CountAsync(a => a.StaffId == me.Id && a.Status == AssessmentStatuses.Draft, ct);
        var finalized = await db.AssessmentProcedures.AsNoTracking().CountAsync(a => a.StaffId == me.Id && a.FinalizedAt != null && a.FinalizedAt >= monthStart, ct);
        return new PsychAssessmentCountsDto(hashes.Count - withCard, drafts, finalized);
    }

    // ---- Створення ----

    public async Task<PsychAssessmentDto> Create(CreatePsychAssessmentRequest request, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        if ((request.ApplicationId is null) == (request.ManualCandidate is null))
            throw PsychErrors.Invalid("Вкажіть рівно одне з: applicationId, manualCandidate.");
        var (activity, heldOn, consent) = await NewProcedure(request.ActivityType, request.HeldOn, request.Consent, ct);
        var consentVersion = await settings.CandidateConsentVersion(ct);
        var now = time.GetUtcNow();

        Assessment card;
        string name;
        AssessmentIdentity identity;
        AssessmentSnapshot snapshot;
        if (request.ApplicationId is { } applicationId)
        {
            var application = await OpenApplication(applicationId, ct);
            var hash = crypto.ApplicationHash(applicationId);
            if (await ByApplication(hash, ct) is { } existing) return await Add(existing, me, activity, heldOn, consent, ct);
            var enterprise = (await org.ListEnterprises(ct)).FirstOrDefault(e => e.DepartmentIds.Contains(application.DepartmentId));
            var recruiter = application.RecruiterId is { } rid ? (await UserNames([rid], ct)).GetValueOrDefault(rid) : null;
            card = new Assessment(hash, crypto.CandidateHash(application.CandidateId), enterprise?.Id, activity, me.Id, heldOn, consentVersion, now, consent);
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
                consent);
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
            // Дві одночасні спроби створити картку заявки: друга бачить першу й додає до неї свою процедуру.
            db.ChangeTracker.Clear();
            return await Add(await ByApplication(card.ApplicationHash!, ct) ?? throw PsychErrors.NotFound(), me, activity, heldOn, consent, ct);
        }
        return await ToDto(card, me, ct);
    }

    /// <summary>
    /// Друга процедура наявної картки — автор картки чи головний. Інший психолог додає свою процедуру до картки заявки з черги
    /// (<see cref="Create"/>): чужа ручна картка для нього — той самий 404, інакше так можна було б відкрити ПІБ її кандидата.
    /// </summary>
    public async Task<PsychAssessmentDto> AddProcedure(Guid id, AddPsychAssessmentProcedureRequest request, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var card = await db.Assessments.FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw PsychErrors.NotFound();
        if (!card.IsAuthor(me.Id) && !me.IsLead) throw PsychErrors.NotFound();
        var (activity, heldOn, consent) = await NewProcedure(request.ActivityType, request.HeldOn, request.Consent, ct);
        if (crypto.UnprotectJson<AssessmentIdentity>(Table, card.Id, "identity", card.IdentityProtected)?.ApplicationId is { } applicationId)
            await OpenApplication(applicationId, ct);
        db.Entry(card).Property<uint>("xmin").OriginalValue = request.Version;
        return await Add(card, me, activity, heldOn, consent, ct);
    }

    private async Task<PsychAssessmentDto> Add(Assessment card, Staff me, string activity, DateOnly heldOn, string consent, CancellationToken ct)
    {
        if (card.Procedures.Any(p => p.ActivityType == activity)) throw Exists(card.Id);
        // Явний Add: ключ процедури задано, тож EF інакше вважав би її наявним рядком.
        var added = card.AddProcedure(activity, me.Id, heldOn, await settings.CandidateConsentVersion(ct), time.GetUtcNow(), consent);
        db.AssessmentProcedures.Add(added);
        Touch(card);
        log.Add(me.Kind, AccessActions.Create, AccessEntityTypes.Assessment, LogIds(added));
        try { await db.SaveChangesAsync(ct); }
        catch (Exception ex) when (PsychErrors.IsUnique(ex, PsychDbContext.AssessmentProcedureIndex)) { throw Exists(card.Id); }
        // Картку саме видаляють: рядок процедури вже нема до чого прив'язати.
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.ForeignKeyViolation })
        {
            throw PsychErrors.NotFound();
        }
        return await ToDto(card, me, ct);
    }

    private async Task<(string Activity, DateOnly HeldOn, string Consent)> NewProcedure(
        string? activityType, DateOnly? heldOn, PsychCandidateConsentRequest? consent, CancellationToken ct)
    {
        if (!ActivityTypes.IsValid(activityType)) throw PsychErrors.Invalid("Вид активності: diagnostics або interview.");
        var date = heldOn ?? throw PsychErrors.Invalid("Вкажіть дату проведення.");
        await EnsureHeldOn(date, ct);
        if (!CandidateConsentSources.IsValid(consent?.Source))
            throw new AppException("consent_required", "Зафіксуйте згоду кандидата (письмову чи усну) перед створенням картки.");
        return (activityType!, date, consent!.Source!);
    }

    private async Task<PsychCheckCandidate> OpenApplication(Guid applicationId, CancellationToken ct)
    {
        var application = await recruiting.Get(applicationId, ct) ?? throw PsychErrors.NotFound();
        // Лише заявка, що є чи була на етапі «Перевірка психолога»: інакше будь-який психолог читав би ПІБ і знімок будь-якої заявки
        // Recruiting. Відповідь без даних заявки.
        if (!application.ReachedPsychCheck)
            throw new AppException("application_not_in_psych_check", "Заявка не проходила етап «Перевірка психолога»: картку створити не можна.");
        if (application.Status is ApplicationStatuses.Rejected or ApplicationStatuses.Withdrawn)
            throw new AppException("application_closed", "Заявку кандидата закрито: картку створити не можна.");
        return application;
    }

    private Task<Assessment?> ByApplication(string hash, CancellationToken ct) => db.Assessments.FirstOrDefaultAsync(a => a.ApplicationHash == hash, ct);

    private static AppException Exists(Guid cardId) =>
        new("assessment_exists", "Процедуру цього виду для кандидата вже створено.", StatusCodes.Status409Conflict,
            new Dictionary<string, object?> { ["assessmentId"] = cardId });

    /// <summary>
    /// Зміна процедури завжди перевіряє й підвищує версію картки (<c>xmin</c>), навіть коли похідні поля картки не змінились: версія в
    /// клієнта одна на всю картку.
    /// </summary>
    private void Touch(Assessment card) => db.Entry(card).Property(a => a.Status).IsModified = true;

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
        // Усім умовам має відповідати одна процедура: «чернетки психолога X» не містять карток, де чернетка чи висновок — колеги.
        if (from is not null || to is not null || status is not null || conclusion is not null || activityType is not null || staffId is not null)
            query = query.Where(a => a.Procedures.Any(p =>
                (from == null || p.HeldOn >= from) && (to == null || p.HeldOn <= to) && (status == null || p.Status == status)
                && (conclusion == null || p.Conclusion == conclusion) && (activityType == null || p.ActivityType == activityType)
                && (staffId == null || p.StaffId == staffId)));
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
                r.IsAuthor(me.Id), r.Conclusion, r.Status, r.Revision, candidate?.Vacancy, candidate?.Department, Refs(r));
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
        return rows.Select(r => new PsychAssessmentHistoryItemDto(r.Id, r.Code, r.HeldOn, r.ActivityType, r.Conclusion, r.Status, Refs(r))).ToList();
    }

    /// <summary>ПІБ і знімок окремим запитом (тогл <c>psych.names-on-demand</c>): автор і головний; рядок view_name до розшифрування.</summary>
    public async Task<PsychAssessmentCandidateDto> ReadCandidate(Guid id, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var card = await db.Assessments.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw PsychErrors.NotFound();
        if (!card.IsAuthor(me.Id) && !me.IsLead) throw PsychErrors.NotFound();
        await log.Write(me.Kind, AccessActions.ViewName, AccessEntityTypes.Assessment, [id], ct);
        return Candidate(card);
    }

    /// <summary>
    /// Дії над процедурою (<see cref="AccessActions.OfProcedure"/>) пишуть у журнал першим її id, другим — id картки (у першої процедури вони
    /// однакові): видно, чий текст прочитано чи змінено, а записи знаходяться за карткою й після видалення процедури.
    /// </summary>
    private static Guid[] LogIds(AssessmentProcedure p) => p.Id == p.AssessmentId ? [p.Id] : [p.Id, p.AssessmentId];

    public async Task<PsychAssessmentCommentDto> ReadComment(Guid id, string? reason, string? procedure, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var card = await db.Assessments.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw PsychErrors.NotFound();
        var p = Pick(card, procedure);
        string? loggedReason = null;
        if (p.StaffId != me.Id)
        {
            // Тексти чужої процедури, зокрема другої в спільній картці, — лише головному й лише з причиною (≥ 10 символів), яка йде в журнал.
            if (!me.IsLead) throw PsychErrors.NotFound();
            loggedReason = RequireReason(reason, "Вкажіть причину перегляду");
        }
        await log.Write(me.Kind, AccessActions.ViewNotes, AccessEntityTypes.Assessment, LogIds(p), ct, loggedReason);
        return new PsychAssessmentCommentDto(
            crypto.UnprotectOrNull(Table, p.Id, "comment", p.CommentProtected),
            crypto.UnprotectOrNull(Table, p.Id, "adaptation_notes", p.AdaptationNotesProtected));
    }

    // ---- Зміни ----

    public async Task<PsychAssessmentDto> Update(Guid id, UpdatePsychAssessmentRequest request, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var (card, p) = await Editable(id, request.Procedure, me, request.Version, ct);
        var activity = request.ActivityType ?? p.ActivityType;
        if (!ActivityTypes.IsValid(activity)) throw PsychErrors.Invalid("Вид активності: diagnostics або interview.");
        if (request.Conclusion is not null && request.ClearConclusion)
            throw PsychErrors.Invalid("Вкажіть або conclusion, або clearConclusion.");
        if (request.Conclusion is not null && !AssessmentConclusions.IsValid(request.Conclusion))
            throw PsychErrors.Invalid("Висновок: recommended, conditional або not_recommended.");
        var heldOn = request.HeldOn ?? p.HeldOn;
        if (heldOn != p.HeldOn) await EnsureHeldOn(heldOn, ct);
        if (card.Procedures.Any(x => x != p && x.ActivityType == activity)) throw Exists(card.Id);
        card.UpdateMeta(p, activity, heldOn, request.ClearConclusion ? null : request.Conclusion ?? p.Conclusion);
        Touch(card);
        log.Add(me.Kind, AccessActions.Update, AccessEntityTypes.Assessment, LogIds(p));
        try { await db.SaveChangesAsync(ct); }
        catch (Exception ex) when (PsychErrors.IsUnique(ex, PsychDbContext.AssessmentProcedureIndex)) { throw Exists(id); }
        return await ToDto(card, me, ct);
    }

    public async Task<PsychAssessmentDto> UpdateComment(Guid id, UpdatePsychAssessmentCommentRequest request, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var (card, p) = await Editable(id, request.Procedure, me, request.Version, ct);
        if (request.Comment is { Length: > MaxTextLength } || request.AdaptationNotes is { Length: > MaxTextLength })
            throw PsychErrors.Invalid($"Коментар і рекомендації — до {MaxTextLength} символів.");
        p.SetComment(
            crypto.ProtectOrNull(Table, p.Id, "comment", request.Comment),
            crypto.ProtectOrNull(Table, p.Id, "adaptation_notes", request.AdaptationNotes));
        Touch(card);
        log.Add(me.Kind, AccessActions.Update, AccessEntityTypes.Assessment, LogIds(p));
        await db.SaveChangesAsync(ct);
        return await ToDto(card, me, ct);
    }

    public async Task<PsychAssessmentDto> Finalize(Guid id, uint version, string? procedure, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var (card, p) = await Editable(id, procedure, me, version, ct);
        card.Finalize(p, time.GetUtcNow());
        log.Add(me.Kind, AccessActions.Finalize, AccessEntityTypes.Assessment, LogIds(p));
        await db.SaveChangesAsync(ct);
        return await ToDto(card, me, ct);
    }

    public async Task<PsychAssessmentDto> Amend(Guid id, AmendPsychAssessmentRequest request, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var (card, p) = await Own(id, request.Procedure, me, request.Version, ct);
        if (!AssessmentConclusions.IsValid(request.Conclusion)) throw PsychErrors.Invalid("Висновок: recommended, conditional або not_recommended.");
        if (request.AdaptationNotes is { Length: > MaxTextLength }) throw PsychErrors.Invalid($"Рекомендації — до {MaxTextLength} символів.");
        var reason = RequireReason(request.Reason, "Вкажіть причину зміни висновку");
        // Редакція без змін (той самий висновок, рекомендації не передано чи вони ті самі) — 422 nothing_changed без нової редакції:
        // інакше «порожня» редакція скасувала б прийняту керівником відповідальність.
        var notesChanged = request.AdaptationNotes is not null
                           && NullIfEmpty(request.AdaptationNotes) != crypto.UnprotectOrNull(Table, p.Id, "adaptation_notes", p.AdaptationNotesProtected);
        if (p.IsFinal && request.Conclusion == p.Conclusion && !notesChanged)
            throw new AppException("nothing_changed", "Висновок і рекомендації не змінено: нова редакція не потрібна.");
        card.Amend(p, request.Conclusion!,
            request.AdaptationNotes is null ? null : crypto.ProtectOrNull(Table, p.Id, "adaptation_notes", request.AdaptationNotes) ?? "",
            time.GetUtcNow());
        log.Add(me.Kind, AccessActions.Amend, AccessEntityTypes.Assessment, LogIds(p), reason);
        await db.SaveChangesAsync(ct);
        return await ToDto(card, me, ct);
    }

    /// <summary>Видалити чернетку процедури; остання процедура видаляється разом із карткою.</summary>
    public async Task Delete(Guid id, uint version, string? procedure, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var (card, p) = await Editable(id, procedure, me, version, ct);
        if (card.Procedures.Count == 1) db.Assessments.Remove(card);
        else
        {
            card.RemoveProcedure(p);
            db.AssessmentProcedures.Remove(p);
            Touch(card);
        }
        log.Add(me.Kind, AccessActions.Delete, AccessEntityTypes.Assessment, LogIds(p));
        await db.SaveChangesAsync(ct);
    }

    // ---- Допоміжне ----

    /// <summary>Процедура за видом; без виду — єдина процедура картки. Вибирати за користувача з двох не можна: 422.</summary>
    private static AssessmentProcedure Pick(Assessment card, string? activityType)
    {
        if (activityType is not null) return card.Procedures.FirstOrDefault(p => p.ActivityType == activityType) ?? throw PsychErrors.NotFound();
        return card.Procedures.Count == 1
            ? card.Procedures[0]
            : throw new AppException("procedure_required", "У картці дві процедури: вкажіть, яку саме (diagnostics чи interview).");
    }

    /// <summary>Змінювати процедуру й передавати її висновок — її автор і головний; іншим, зокрема автору другої процедури, — той самий 404.</summary>
    private async Task<(Assessment Card, AssessmentProcedure Procedure)> Own(Guid id, string? procedure, Staff me, uint version, CancellationToken ct)
    {
        var card = await db.Assessments.FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw PsychErrors.NotFound();
        if (!card.IsAuthor(me.Id) && !me.IsLead) throw PsychErrors.NotFound();
        var p = Pick(card, procedure);
        if (p.StaffId != me.Id && !me.IsLead) throw PsychErrors.NotFound();
        db.Entry(card).Property<uint>("xmin").OriginalValue = version;
        return (card, p);
    }

    private async Task<(Assessment Card, AssessmentProcedure Procedure)> Editable(Guid id, string? procedure, Staff me, uint version, CancellationToken ct)
    {
        var own = await Own(id, procedure, me, version, ct);
        own.Procedure.EnsureDraft();
        return own;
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
        var staffNames = await StaffNames(a.Procedures.Select(p => p.StaffId).Append(a.StaffId), ct);
        // F-701: ПІБ і знімок (з рекрутером) — лише авторам процедур і головному; колегам служби картка без кандидата (є Code).
        var showCandidate = (a.IsAuthor(me.Id) || me.IsLead) && !await NamesOnDemand(ct);
        var procedures = Ordered(a).Select(p => new PsychAssessmentProcedureDto(
            p.ActivityType, p.HeldOn, p.StaffId, staffNames.GetValueOrDefault(p.StaffId, ""), p.StaffId == me.Id,
            new PsychAssessmentConsentDto(p.ConsentVersion, p.ConsentAt, p.ConsentSource), p.Conclusion, p.Status, p.FinalizedAt, p.Revision, p.AmendedAt,
            p.CommentProtected is not null, p.AdaptationNotesProtected is not null, db.Entry(p).Property<uint>("xmin").CurrentValue)).ToList();
        return new PsychAssessmentDto(a.Id, a.Code, !a.IsManual, showCandidate ? Candidate(a) : null, a.EnterpriseId, a.ActivityType, a.HeldOn,
            a.StaffId, staffNames.GetValueOrDefault(a.StaffId, ""), a.IsAuthor(me.Id), new PsychAssessmentConsentDto(a.ConsentVersion, a.ConsentAt, a.ConsentSource),
            a.Conclusion, a.Status, a.FinalizedAt, a.Revision, a.AmendedAt, procedures.Any(p => p.HasComment), procedures.Any(p => p.HasAdaptationNotes),
            a.ResponsibilityAt, a.ResponsibilityRevision, a.ResponsibilityCurrent, db.Entry(a).Property<uint>("xmin").CurrentValue, procedures,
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
