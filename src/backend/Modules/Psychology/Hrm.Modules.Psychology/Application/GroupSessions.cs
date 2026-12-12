using System.Text;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Psychology.Domain;
using Hrm.Modules.Psychology.Infrastructure;
using Hrm.Platform.Domain;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Psychology.Application;

/// <summary>
/// Нове групове заняття. <c>title</c> для сеансу БСТ за замовчуванням — «Сеанс БСТ»; для інших видів обов'язковий. Анонс (назва, опис, мета)
/// бачать працівники аудиторії: без персональних даних. Ведучий — <c>hostStaffId</c> (психолог служби) або <c>hostName</c> (зовнішній, лише
/// ім'я); обидва порожні — веде відповідальний (автор). Посилання на зустріч — лише для <c>online</c>, місце — обов'язкове для <c>in_person</c>.
/// </summary>
public sealed record CreatePsychGroupSessionRequest(
    string? Kind, string? Title, string? Description, string? Goal, Guid? HostStaffId, [property: Sensitive] string? HostName,
    DateTimeOffset? StartsAt, DateTimeOffset? EndsAt, string? Format, string? Location, [property: Sensitive] string? MeetingLink, int? Capacity,
    bool? WaitlistEnabled, IReadOnlyList<Guid>? AudienceEnterpriseIds, bool? InviteOnly, Guid? EnterpriseId, bool? FeedbackEnabled)
{
    // ToString записів не друкує імена й посилання (логи, винятки).
    private bool PrintMembers(StringBuilder builder) => false;
}

/// <summary>
/// Часткова зміна заняття (чернетки чи опублікованого): <c>null</c> лишає збережене значення; порожній рядок у <c>description</c>, <c>goal</c>,
/// <c>location</c>, <c>meetingLink</c> очищає поле; <c>hostName = ""</c> прибирає ведучого (веде відповідальний). <c>kind</c> змінюється лише в
/// чернетці (409 <c>kind_locked</c>). <c>version</c> — <c>xmin</c> заняття (409 <c>concurrency</c>).
/// </summary>
public sealed record UpdatePsychGroupSessionRequest(
    string? Kind, string? Title, string? Description, string? Goal, Guid? HostStaffId, [property: Sensitive] string? HostName,
    DateTimeOffset? StartsAt, DateTimeOffset? EndsAt, string? Format, string? Location, [property: Sensitive] string? MeetingLink, int? Capacity,
    bool? WaitlistEnabled, IReadOnlyList<Guid>? AudienceEnterpriseIds, bool? InviteOnly, Guid? EnterpriseId, bool? FeedbackEnabled, uint Version,
    bool ClearEnterprise = false)
{
    // ToString записів не друкує імена й посилання (логи, винятки).
    private bool PrintMembers(StringBuilder builder) => false;
}

/// <summary>Дія над заняттям з версією рядка (<c>xmin</c>).</summary>
public sealed record PsychGroupVersionRequest(uint Version);

/// <summary>
/// Учасник, якого додає психолог: рівно одне з <c>clientId</c> (наявний клієнт служби), <c>personId</c> (працівник з Org) і <c>manualClient</c>
/// (вручну, зокрема без облікового запису HRM). Згода — усна, її фіксує психолог (<c>consent_source = psychologist</c>), як у консультаціях.
/// <c>allowOverCapacity</c> — додати понад місткість.
/// </summary>
public sealed record AddPsychGroupParticipantRequest(Guid? ClientId, Guid? PersonId, ManualClientRequest? ManualClient, bool AllowOverCapacity = false)
{
    // ToString записів не друкує ПІБ (логи, винятки).
    private bool PrintMembers(StringBuilder builder) => false;
}

/// <summary>
/// Заняття для психологів служби. <c>Code</c> — показ <c>Г-0012</c>; <c>Mode</c> — <c>individual</c> (місткість 1) чи <c>group</c>.
/// <c>MeetingLink</c> і <c>Summary</c> розшифровуються лише після рядка журналу доступу. <c>CanEdit</c> — викликач може змінювати заняття
/// (відповідальний, ведучий-психолог, головний).
/// </summary>
public sealed record PsychGroupSessionDto(
    Guid Id, long Code, string Kind, string Title, string? Description, string? Goal, Guid StaffId, string StaffName, Guid? HostStaffId,
    string? HostStaffName, [property: Sensitive] string? HostName, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string Format, string? Location,
    [property: Sensitive] string? MeetingLink, string Mode, int Capacity, int SeatsTaken, int Waitlisted, bool WaitlistEnabled,
    IReadOnlyList<Guid> AudienceEnterpriseIds, bool InviteOnly, Guid? EnterpriseId, bool FeedbackEnabled, string Status, DateTimeOffset? PublishedAt,
    DateTimeOffset? CancelledAt, DateTimeOffset? HeldAt, int ExtraParticipants, [property: Sensitive] string? Summary, bool CanEdit, uint Version)
{
    // ToString записів не друкує імена, посилання й підсумок (логи, винятки).
    private bool PrintMembers(StringBuilder builder) => false;
}

/// <summary>Рядок списку занять: без імен учасників, посилання й підсумку — лише лічильники.</summary>
public sealed record PsychGroupSessionListItemDto(
    Guid Id, long Code, string Kind, string Title, Guid StaffId, string StaffName, Guid? HostStaffId, string? HostStaffName,
    [property: Sensitive] string? HostName, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string Format, string Mode, int Capacity, int SeatsTaken,
    int Waitlisted, string Status, bool InviteOnly, bool CanEdit)
{
    // ToString записів не друкує імена (логи, винятки).
    private bool PrintMembers(StringBuilder builder) => false;
}

public sealed record PsychGroupSessionPageDto(IReadOnlyList<PsychGroupSessionListItemDto> Items, string? NextCursor);

/// <summary>
/// Учасник заняття (лише психологам). Із тоглом <c>psych.names-on-demand</c> <c>FullName</c> — <c>null</c>: ім'я віддає
/// <c>readPsychClientName</c>. <c>WaitlistPosition</c> — позиція в листі очікування (1…), лише для <c>waitlisted</c>. <c>HasAccount</c> — у
/// клієнта є обліковий запис HRM (лише такий учасник отримує повідомлення).
/// </summary>
public sealed record PsychGroupParticipantDto(
    Guid RegistrationId, Guid ClientId, long ClientCode, [property: Sensitive] string? FullName, string Status, string Source, int? WaitlistPosition,
    bool HasAccount, DateTimeOffset RegisteredAt, DateTimeOffset? PromotedAt, DateTimeOffset? CancelledAt)
{
    // ToString записів не друкує ПІБ (логи, винятки).
    private bool PrintMembers(StringBuilder builder) => false;
}

/// <summary>
/// Групові заняття в робочому просторі психолога (TDD зрізу 3, PR 1): створення, зміна, публікація, скасування, видалення чернетки, учасники
/// від психолога. Лічильники місць — <see cref="GroupSeats"/> (умовні оновлення в транзакції з реєстрацією). Кожна зміна, список учасників і
/// перегляд посилання чи підсумку — у <c>psych.access_log</c>; читання — до розшифрування (fail-closed, 503 <c>access_log_unavailable</c>).
/// </summary>
public sealed class GroupSessionService(
    PsychDbContext db, PsychGate gate, ClientService clients, PsychCrypto crypto, PsychAccessLogger log, PsychSettings settings,
    IEmployeeDirectory org, TimeProvider time)
{
    public const string Table = "group_session";
    public const int PageSize = 50;

    // ---- Читання ----

    public async Task<PsychGroupSessionPageDto> List(
        DateTimeOffset? from, DateTimeOffset? to, string? kind, string? status, Guid? staffId, string? cursor, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var query = db.GroupSessions.AsNoTracking().AsQueryable();
        if (from is { } f) query = query.Where(s => s.StartsAt >= f);
        if (to is { } t) query = query.Where(s => s.StartsAt < t);
        if (kind is not null) query = query.Where(s => s.Kind == kind);
        if (status is not null) query = query.Where(s => s.Status == status);
        if (staffId is { } staff) query = query.Where(s => s.StaffId == staff || s.HostStaffId == staff);
        if (cursor is not null)
        {
            var (startsAt, lastId) = ParseCursor(cursor);
            query = query.Where(s => s.StartsAt > startsAt || (s.StartsAt == startsAt && s.Id.CompareTo(lastId) > 0));
        }
        var rows = await query.OrderBy(s => s.StartsAt).ThenBy(s => s.Id).Take(PageSize + 1).ToListAsync(ct);
        var next = rows.Count > PageSize ? Cursor(rows[PageSize - 1]) : null;
        if (rows.Count > PageSize) rows.RemoveAt(PageSize);
        // Без журналу: у списку немає імен учасників, посилань і підсумків — лише анонс і лічильники.
        var names = await StaffNames(rows.Select(r => r.StaffId).Concat(rows.Where(r => r.HostStaffId is not null).Select(r => r.HostStaffId!.Value)), ct);
        return new PsychGroupSessionPageDto(rows.Select(s => new PsychGroupSessionListItemDto(
            s.Id, s.Code, s.Kind, s.Title, s.StaffId, names.GetValueOrDefault(s.StaffId, ""), s.HostStaffId,
            s.HostStaffId is { } h ? names.GetValueOrDefault(h) : null, s.HostName, s.StartsAt, s.EndsAt, s.Format, GroupRules.Mode(s.Capacity),
            s.Capacity, s.SeatsTaken, s.Waitlisted, s.Status, s.InviteOnly, s.CanEdit(me))).ToList(), next);
    }

    public async Task<PsychGroupSessionDto> Get(Guid id, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        // Відстежуваний запит: версія рядка (xmin) береться з відстеження.
        var session = await db.GroupSessions.FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw PsychErrors.NotFound();
        // Fail-closed: посилання на зустріч і підсумок ведучого розшифровуються лише після рядка view.
        if (session.MeetingLinkProtected is not null || session.SummaryProtected is not null)
            await log.Write(me.Kind, AccessActions.View, AccessEntityTypes.GroupSession, [id], ct);
        return await ToDto(session, me, ct);
    }

    private static string Cursor(GroupSession s) => Convert.ToBase64String(Encoding.UTF8.GetBytes($"{s.StartsAt.UtcTicks}|{s.Id:D}"));

    private static (DateTimeOffset StartsAt, Guid Id) ParseCursor(string cursor)
    {
        try
        {
            var parts = Encoding.UTF8.GetString(Convert.FromBase64String(cursor)).Split('|');
            return (new DateTimeOffset(long.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture), TimeSpan.Zero), Guid.Parse(parts[1]));
        }
        catch (Exception ex) when (ex is FormatException or IndexOutOfRangeException or OverflowException or ArgumentOutOfRangeException)
        {
            throw PsychErrors.Invalid("Некоректний курсор.");
        }
    }

    // ---- Створення й зміна ----

    public async Task<PsychGroupSessionDto> Create(CreatePsychGroupSessionRequest request, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        if (!GroupKinds.IsValid(request.Kind)) throw PsychErrors.Invalid("Вид заняття: bst, training, webinar, group_meeting або lecture.");
        var kind = request.Kind!;
        var startsAt = request.StartsAt ?? throw PsychErrors.Invalid("Вкажіть початок заняття.");
        var endsAt = request.EndsAt ?? throw PsychErrors.Invalid("Вкажіть кінець заняття.");
        GroupRules.EnsureTimes(startsAt, endsAt, time.GetUtcNow());
        var format = request.Format ?? throw PsychErrors.Invalid("Вкажіть формат заняття.");
        var location = Clean(request.Location, GroupRules.LocationMax, "Місце");
        GroupRules.EnsureFormat(format, location);
        var capacity = request.Capacity ?? throw PsychErrors.Invalid("Вкажіть місткість заняття.");

        var session = new GroupSession(kind, me.Id, capacity);
        session.SetCapacity(capacity);
        session.SetAnnouncement(Title(request.Title, kind), Clean(request.Description, GroupRules.DescriptionMax, "Опис"), Clean(request.Goal, GroupRules.GoalMax, "Мета"));
        var (hostStaff, hostName) = await Host(request.HostStaffId, request.HostName, null, null, ct);
        session.SetHost(hostStaff, hostName);
        session.SetTimeAndPlace(startsAt, endsAt, format, format == Formats.InPerson ? location : null);
        session.SetMeetingLink(format == Formats.Online
            ? crypto.ProtectOrNull(Table, session.Id, "meeting_link", Clean(request.MeetingLink, GroupRules.MeetingLinkMax, "Посилання"))
            : null);
        var audience = await Audience(request.AudienceEnterpriseIds ?? [], request.EnterpriseId, ct);
        session.SetOptions(request.WaitlistEnabled ?? true, audience, request.InviteOnly ?? false, request.EnterpriseId,
            request.FeedbackEnabled ?? GroupRules.DefaultFeedback(kind));
        db.GroupSessions.Add(session);
        log.Add(me.Kind, AccessActions.Create, AccessEntityTypes.GroupSession, [session.Id]);
        await db.SaveChangesAsync(ct);
        return await ToDto(session, me, ct);
    }

    public async Task<PsychGroupSessionDto> Update(Guid id, UpdatePsychGroupSessionRequest request, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var session = await Editable(id, me, request.Version, ct);
        if (request.Kind is { } kind)
        {
            if (!GroupKinds.IsValid(kind)) throw PsychErrors.Invalid("Вид заняття: bst, training, webinar, group_meeting або lecture.");
            session.SetKind(kind);
        }

        var startsAt = request.StartsAt ?? session.StartsAt;
        var endsAt = request.EndsAt ?? session.EndsAt;
        if (startsAt != session.StartsAt || endsAt != session.EndsAt) GroupRules.EnsureTimes(startsAt, endsAt, time.GetUtcNow());
        var format = request.Format ?? session.Format;
        var location = request.Location is null ? session.Location : Clean(request.Location, GroupRules.LocationMax, "Місце");
        if (format != Formats.InPerson) location = null;
        GroupRules.EnsureFormat(format, location);
        if (request.Capacity is { } capacity) session.SetCapacity(capacity);

        var title = request.Title is null ? session.Title : Title(request.Title, session.Kind);
        var description = request.Description is null ? session.Description : Clean(request.Description, GroupRules.DescriptionMax, "Опис");
        var goal = request.Goal is null ? session.Goal : Clean(request.Goal, GroupRules.GoalMax, "Мета");
        session.SetAnnouncement(title, description, goal);
        var (hostStaff, hostName) = await Host(request.HostStaffId, request.HostName, session.HostStaffId, session.HostName, ct);
        session.SetHost(hostStaff, hostName);

        var rescheduled = GroupRules.IsReschedule(session.StartsAt, session.EndsAt, session.Format, session.Location, startsAt, endsAt, format, location);
        session.SetTimeAndPlace(startsAt, endsAt, format, location);
        if (format != Formats.Online) session.SetMeetingLink(null);
        else if (request.MeetingLink is not null)
            session.SetMeetingLink(crypto.ProtectOrNull(Table, session.Id, "meeting_link", Clean(request.MeetingLink, GroupRules.MeetingLinkMax, "Посилання")));

        var enterpriseId = request.ClearEnterprise ? null : request.EnterpriseId ?? session.EnterpriseId;
        var audience = request.AudienceEnterpriseIds is null && request.EnterpriseId is null
            ? session.AudienceEnterpriseIds
            : await Audience(request.AudienceEnterpriseIds ?? session.AudienceEnterpriseIds, request.EnterpriseId, ct);
        session.SetOptions(request.WaitlistEnabled ?? session.WaitlistEnabled, audience, request.InviteOnly ?? session.InviteOnly, enterpriseId,
            request.FeedbackEnabled ?? session.FeedbackEnabled);

        // Перенесення опублікованого заняття з учасниками чи листом очікування: нагадування — наново, подія для повідомлень (PR 4).
        if (rescheduled && session.Status == GroupSessionStatuses.Published && (session.SeatsTaken > 0 || session.Waitlisted > 0))
        {
            var active = await db.GroupRegistrations.Where(r => r.SessionId == id
                && (r.Status == GroupRegistrationStatuses.Registered || r.Status == GroupRegistrationStatuses.Waitlisted)).ToListAsync(ct);
            foreach (var registration in active) registration.ResetReminders();
            session.RaiseRescheduled();
        }
        log.Add(me.Kind, AccessActions.Update, AccessEntityTypes.GroupSession, [id]);
        await db.SaveChangesAsync(ct);
        return await ToDto(session, me, ct);
    }

    public async Task<PsychGroupSessionDto> Publish(Guid id, uint version, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var session = await Editable(id, me, version, ct);
        session.Publish(time.GetUtcNow());
        log.Add(me.Kind, AccessActions.Publish, AccessEntityTypes.GroupSession, [id]);
        await db.SaveChangesAsync(ct);
        return await ToDto(session, me, ct);
    }

    /// <summary>Скасування: усі <c>registered</c> і <c>waitlisted</c> → <c>session_cancelled</c>, лічильники → 0, подія для повідомлень.</summary>
    public async Task<PsychGroupSessionDto> Cancel(Guid id, uint version, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var now = time.GetUtcNow();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var session = await Editable(id, me, version, ct);
        session.Cancel(now);
        var active = await db.GroupRegistrations.Where(r => r.SessionId == id
            && (r.Status == GroupRegistrationStatuses.Registered || r.Status == GroupRegistrationStatuses.Waitlisted)).ToListAsync(ct);
        foreach (var registration in active) registration.SessionCancelled(now);
        log.Add(me.Kind, AccessActions.Cancel, AccessEntityTypes.GroupSession, [id]);
        // Спершу заняття з перевіркою xmin, потім лічильники: умовне оновлення змінює xmin рядка.
        await db.SaveChangesAsync(ct);
        await GroupSeats.Reset(db, id, ct);
        await tx.CommitAsync(ct);
        await db.Entry(session).ReloadAsync(ct);
        return await ToDto(session, me, ct);
    }

    /// <summary>Видалення чернетки без учасників (скасовані реєстрації видаляються явно, кожна — у <c>change_log</c>).</summary>
    public async Task Delete(Guid id, uint version, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var session = await Editable(id, me, version, ct);
        session.EnsureDeletable();
        var registrations = await db.GroupRegistrations.Where(r => r.SessionId == id).ToListAsync(ct);
        if (registrations.Any(r => r.IsActive))
            throw new AppException("session_has_participants", "У чернетці є учасники: спершу скасуйте їхню участь.", StatusCodes.Status409Conflict);
        db.GroupRegistrations.RemoveRange(registrations);
        db.GroupSessions.Remove(session);
        log.Add(me.Kind, AccessActions.Delete, AccessEntityTypes.GroupSession, [id]);
        await db.SaveChangesAsync(ct);
    }

    // ---- Учасники ----

    /// <summary>Учасники й лист очікування. Рядок <c>list</c> з id реєстрацій і клієнтів зберігається до розшифрування імен.</summary>
    public async Task<IReadOnlyList<PsychGroupParticipantDto>> Participants(Guid id, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        if (!await db.GroupSessions.AsNoTracking().AnyAsync(s => s.Id == id, ct)) throw PsychErrors.NotFound();
        var rows = await db.GroupRegistrations.AsNoTracking().Where(r => r.SessionId == id).ToListAsync(ct);
        if (rows.Count == 0) return [];
        await log.Write(me.Kind, AccessActions.List, AccessEntityTypes.GroupRegistration, rows.Select(r => r.Id).Concat(rows.Select(r => r.ClientId)), ct);
        var clientIds = rows.Select(r => r.ClientId).Distinct().ToList();
        var clientRows = await db.Clients.AsNoTracking().Where(c => clientIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, ct);
        var hide = await clients.NamesOnDemand(ct);
        var waitlist = rows.Where(r => r.Status == GroupRegistrationStatuses.Waitlisted).OrderBy(r => r.WaitlistSeq).ThenBy(r => r.CreatedAt)
            .Select((r, i) => (r.Id, Position: i + 1)).ToDictionary(x => x.Id, x => x.Position);
        return rows
            .OrderBy(r => r.Status switch { GroupRegistrationStatuses.Registered => 0, GroupRegistrationStatuses.Waitlisted => 1, _ => 2 })
            .ThenBy(r => waitlist.GetValueOrDefault(r.Id)).ThenBy(r => r.CreatedAt)
            .Select(r => Participant(r, clientRows[r.ClientId], hide, waitlist.TryGetValue(r.Id, out var p) ? p : null)).ToList();
    }

    public async Task<PsychGroupParticipantDto> AddParticipant(Guid id, AddPsychGroupParticipantRequest request, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var session = await db.GroupSessions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw PsychErrors.NotFound();
        if (!session.CanEdit(me)) throw PsychErrors.NotFound();
        session.EnsureEditable();
        var now = time.GetUtcNow();
        if (session.EndsAt <= now) throw new AppException("too_late_to_change", "Заняття вже закінчилося: додати учасника не можна.");
        if (new[] { request.ClientId is not null, request.PersonId is not null, request.ManualClient is not null }.Count(x => x) != 1)
            throw PsychErrors.Invalid("Вкажіть рівно одне з: clientId, personId, manualClient.");
        // Попередня (не остаточна) перевірка місця: повний запит не заводить нового клієнта. Остаточно вирішує умовне оновлення нижче.
        if (!request.AllowOverCapacity && (session.SeatsTaken >= session.Capacity || session.Waitlisted > 0)) throw SessionFull();

        var consent = await settings.ConsentVersion(ct);
        Client client;
        if (request.ClientId is { } clientId)
            client = await db.Clients.FirstOrDefaultAsync(c => c.Id == clientId, ct) ?? throw PsychErrors.NotFound();
        else if (request.PersonId is { } personId)
            client = await clients.EnsureForPerson(personId, consent, ct, groupOnly: true);
        else
            client = await clients.CreateManual(request.ManualClient!, consent, ct, groupOnly: true);
        await EnsureNotRegistered(id, client.Id, ct);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await GroupSeats.TakeSeat(db, id, request.AllowOverCapacity, ct))
        {
            var status = await db.GroupSessions.AsNoTracking().Where(s => s.Id == id).Select(s => s.Status).FirstAsync(ct);
            GroupSession.EnsureEditable(status);
            throw SessionFull();
        }
        var registration = GroupRegistration.ByStaff(id, client.Id);
        db.GroupRegistrations.Add(registration);
        client.Touch(now);
        log.Add(me.Kind, AccessActions.Create, AccessEntityTypes.GroupRegistration, [registration.Id, client.Id]);
        try { await db.SaveChangesAsync(ct); }
        catch (Exception ex) when (PsychErrors.IsUnique(ex, PsychDbContext.GroupRegistrationActiveIndex))
        {
            // Друге одночасне додавання того самого клієнта: відкат транзакції повертає й лічильник.
            throw AlreadyRegistered();
        }
        await tx.CommitAsync(ct);
        return Participant(registration, client, await clients.NamesOnDemand(ct), null);
    }

    /// <summary>
    /// Скасування участі психологом до кінця заняття: реєстрація — через відстеження з <c>xmin</c> (у <c>change_log</c>), потім лічильник.
    /// Конфлікт <c>xmin</c> — перечитати й повторити транзакцію один раз, далі 409 <c>concurrency</c>.
    /// </summary>
    public async Task CancelParticipant(Guid id, Guid registrationId, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var session = await db.GroupSessions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw PsychErrors.NotFound();
        if (!session.CanEdit(me)) throw PsychErrors.NotFound();
        session.EnsureEditable();
        var now = time.GetUtcNow();
        if (session.EndsAt <= now) throw new AppException("too_late_to_change", "Заняття вже закінчилося: скасувати участь не можна.");

        for (var attempt = 0; ; attempt++)
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var registration = await db.GroupRegistrations.FirstOrDefaultAsync(r => r.Id == registrationId && r.SessionId == id, ct)
                ?? throw PsychErrors.NotFound();
            var previous = registration.CancelByStaff(now);
            log.Add(me.Kind, AccessActions.Cancel, AccessEntityTypes.GroupRegistration, [registrationId]);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException) when (attempt == 0)
            {
                await tx.RollbackAsync(ct);
                db.ChangeTracker.Clear();
                continue;
            }
            await GroupSeats.Release(db, id, previous == GroupRegistrationStatuses.Registered, ct);
            await tx.CommitAsync(ct);
            return;
        }
    }

    // ---- Допоміжне ----

    private async Task<GroupSession> Editable(Guid id, Staff me, uint version, CancellationToken ct)
    {
        var session = await db.GroupSessions.FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw PsychErrors.NotFound();
        // Чуже заняття для зміни — той самий 404, що й неіснуюче.
        if (!session.CanEdit(me)) throw PsychErrors.NotFound();
        session.EnsureEditable();
        db.Entry(session).Property<uint>("xmin").OriginalValue = version;
        return session;
    }

    private async Task EnsureNotRegistered(Guid sessionId, Guid clientId, CancellationToken ct)
    {
        if (await db.GroupRegistrations.AsNoTracking().AnyAsync(r => r.SessionId == sessionId && r.ClientId == clientId
                && (r.Status == GroupRegistrationStatuses.Registered || r.Status == GroupRegistrationStatuses.Waitlisted), ct))
            throw AlreadyRegistered();
    }

    private static AppException AlreadyRegistered() =>
        new("already_registered", "Цей учасник уже записаний на заняття.", StatusCodes.Status409Conflict);

    private static AppException SessionFull() =>
        new("session_full", "Вільних місць немає. Щоб додати понад місткість, передайте allowOverCapacity.", StatusCodes.Status409Conflict);

    private static string Title(string? title, string kind)
    {
        var value = title?.Trim();
        if (string.IsNullOrEmpty(value)) value = GroupRules.DefaultTitle(kind);
        if (string.IsNullOrEmpty(value)) throw PsychErrors.Invalid("Вкажіть назву заняття.");
        if (value.Length > GroupRules.TitleMax) throw PsychErrors.Invalid($"Назва — до {GroupRules.TitleMax} символів.");
        return value;
    }

    /// <summary>Обрізає пробіли; порожній рядок — null; довший за межу — 422 validation.</summary>
    private static string? Clean(string? value, int max, string field)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return null;
        if (trimmed.Length > max) throw PsychErrors.Invalid($"{field} — до {max} символів.");
        return trimmed;
    }

    /// <summary>
    /// Ведучий: <paramref name="staffId"/> — активний психолог служби; <paramref name="name"/> — зовнішній (порожній рядок прибирає ведучого);
    /// обидва null — без змін (<paramref name="currentStaff"/>, <paramref name="currentName"/>).
    /// </summary>
    private async Task<(Guid? Staff, string? Name)> Host(Guid? staffId, string? name, Guid? currentStaff, string? currentName, CancellationToken ct)
    {
        if (staffId is not null && !string.IsNullOrWhiteSpace(name)) throw PsychErrors.Invalid("Ведучий — або hostStaffId, або hostName.");
        if (staffId is { } id)
        {
            if (!await db.Staff.AsNoTracking().AnyAsync(s => s.Id == id && s.Active, ct)) throw PsychErrors.Invalid("Ведучий — активний психолог служби.");
            return (id, null);
        }
        if (name is not null) return (null, Clean(name, GroupRules.HostNameMax, "Ім'я ведучого"));
        return (currentStaff, currentName);
    }

    /// <summary>Підприємства аудиторії й проведення мають існувати в Org.</summary>
    private async Task<List<Guid>> Audience(IEnumerable<Guid> audience, Guid? enterpriseId, CancellationToken ct)
    {
        var list = audience.Distinct().ToList();
        if (list.Count > GroupRules.AudienceMax) throw PsychErrors.Invalid($"Аудиторія — до {GroupRules.AudienceMax} підприємств.");
        if (list.Count == 0 && enterpriseId is null) return list;
        var known = (await org.ListEnterprises(ct)).Select(e => e.Id).ToHashSet();
        if (list.Any(e => !known.Contains(e)) || (enterpriseId is { } e2 && !known.Contains(e2))) throw PsychErrors.Invalid("Невідоме підприємство.");
        return list;
    }

    private PsychGroupParticipantDto Participant(GroupRegistration r, Client client, bool hideName, int? position)
    {
        var view = clients.Describe(client, hideName);
        return new PsychGroupParticipantDto(r.Id, client.Id, client.Code, view.FullName, r.Status, r.Source, position, client.UserHash is not null,
            r.CreatedAt, r.PromotedAt, r.CancelledAt);
    }

    /// <summary>DTO заняття; викликає лише той, хто вже записав журнал (перегляд) чи дію (зміна) в цьому запиті.</summary>
    private async Task<PsychGroupSessionDto> ToDto(GroupSession s, Staff me, CancellationToken ct)
    {
        var names = await StaffNames(s.HostStaffId is { } host ? [s.StaffId, host] : [s.StaffId], ct);
        return new PsychGroupSessionDto(s.Id, s.Code, s.Kind, s.Title, s.Description, s.Goal, s.StaffId, names.GetValueOrDefault(s.StaffId, ""),
            s.HostStaffId, s.HostStaffId is { } h ? names.GetValueOrDefault(h) : null, s.HostName, s.StartsAt, s.EndsAt, s.Format, s.Location,
            crypto.UnprotectOrNull(Table, s.Id, "meeting_link", s.MeetingLinkProtected), GroupRules.Mode(s.Capacity), s.Capacity, s.SeatsTaken,
            s.Waitlisted, s.WaitlistEnabled, s.AudienceEnterpriseIds, s.InviteOnly, s.EnterpriseId, s.FeedbackEnabled, s.Status, s.PublishedAt,
            s.CancelledAt, s.HeldAt, s.ExtraParticipants, crypto.UnprotectOrNull(Table, s.Id, "summary", s.SummaryProtected), s.CanEdit(me),
            db.Entry(s).Property<uint>("xmin").CurrentValue);
    }

    private Task<Dictionary<Guid, string>> StaffNames(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return db.Staff.AsNoTracking().Where(s => list.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.DisplayName, ct);
    }
}
