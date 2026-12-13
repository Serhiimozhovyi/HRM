using Hrm.Modules.Psychology.Domain;
using Hrm.Modules.Psychology.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Psychology.Application;

/// <summary>Картка заходу. <c>MeetingLink</c> — шифрується; <c>null</c> у PUT прибирає посилання.</summary>
public sealed record GroupEventRequest(
    string Kind, string Title, string? Description, string? Goal, Guid? HostStaffId, string? HostExternal,
    DateTimeOffset StartsAt, DateTimeOffset EndsAt, string Format, string? Location, [property: Sensitive] string? MeetingLink,
    int? Capacity, IReadOnlyList<Guid>? AudienceEnterpriseIds, bool SelfRegistration, DateTimeOffset? RegistrationClosesAt, uint? Version);

public sealed record CancelGroupEventRequest([property: Sensitive] string? Reason, uint? Version);

/// <summary>Учасник: рівно одне з clientId, personId, manualClient; <c>ConsentGiven</c> — психолог підтверджує усну згоду людини.</summary>
public sealed record AddGroupParticipantRequest(Guid? ClientId, Guid? PersonId, ManualClientRequest? ManualClient, bool ConsentGiven);

public sealed record GroupAttendanceItem(Guid ParticipantId, bool Attended);

/// <summary>
/// Відвідування й підсумок (PR 2). <c>Items</c> — позначки «був» / «не був» (неназвані учасники не змінюються); <c>HeldCount</c> — фактична
/// кількість (без неї — кількість позначених «був»); <c>Summary</c> — нотатка про проведення (шифрується; порожня прибирає).
/// <c>Version</c> обов'язкова для повторного збереження вже проведеного заходу.
/// </summary>
public sealed record GroupAttendanceRequest(IReadOnlyList<GroupAttendanceItem>? Items, int? HeldCount, [property: Sensitive] string? Summary, uint? Version);

/// <summary>Рядок плитки головної: без учасників і змісту. <c>Overdue</c> — закінчився понад <c>psych.booking.auto-no-show-days</c> тому.</summary>
public sealed record GroupDashboardItemDto(Guid Id, string Kind, string Title, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string Format, int? Capacity, int Taken,
    string Status, bool Overdue);

/// <summary>Плитки головної психолога: «Найближчі заходи» й «Без підсумку» (заходи, які я веду, створив для зовнішнього ведучого; головному — усі).</summary>
public sealed record GroupDashboardDto(IReadOnlyList<GroupDashboardItemDto> Upcoming, IReadOnlyList<GroupDashboardItemDto> WithoutSummary, int WithoutSummaryCount);

/// <summary>
/// Захід для психолога. Посилання на зустріч і причину скасування бачать лише ті, хто змінює картку (<c>CanEdit</c>);
/// <c>CanSeeParticipants</c> — ведучий (для зовнішнього — автор) і головний.
/// </summary>
public sealed record GroupEventDto(
    Guid Id, string Kind, string Title, string? Description, string? Goal, Guid? HostStaffId, string? HostName, string? HostExternal,
    DateTimeOffset StartsAt, DateTimeOffset EndsAt, string Format, string? Location, string? MeetingLink, int? Capacity, int Taken,
    IReadOnlyList<Guid> AudienceEnterpriseIds, bool SelfRegistration, DateTimeOffset? RegistrationClosesAt, string Status,
    string? CancelledReason, DateTimeOffset? CancelledAt, bool CanEdit, bool CanSeeParticipants, uint Version,
    int? HeldCount = null, string? Summary = null, DateTimeOffset? FeedbackClosesAt = null, DateTimeOffset? FeedbackClosedAt = null);

/// <summary>Учасник. PR 4: <c>WaitlistPosition</c> — місце в листі очікування (1 — перший), <c>OfferExpiresAt</c> — строк запропонованого місця.</summary>
public sealed record GroupParticipantDto(
    Guid Id, ClientView Client, string Status, string Source, int ConsentVersion, string ConsentSource, DateTimeOffset CreatedAt,
    int? WaitlistPosition = null, DateTimeOffset? OfferExpiresAt = null);

/// <summary>
/// Групові заходи психслужби (TDD «Психологія, зріз 3», PR 1; ADR-0026). Картки бачать усі психологи служби; учасників — лише ведучий
/// (для зовнішнього ведучого — автор картки) і головний, іншим — 404. Місткість — під <c>SELECT … FOR UPDATE</c> рядка заходу.
/// </summary>
public sealed class GroupService(
    PsychDbContext db, PsychGate gate, ClientService clients, PsychCrypto crypto, PsychAccessLogger log, PsychSettings settings, TimeProvider time,
    Hrm.Modules.Org.Contracts.IEmployeeDirectory org, GroupWaitlist waitlist)
{
    /// <summary>Підприємства Org для вибору аудиторії заходу (PR 3).</summary>
    public async Task<IReadOnlyList<PsychEnterpriseDto>> Enterprises(CancellationToken ct)
    {
        await gate.RequireStaff(ct);
        return (await org.ListEnterprises(ct)).OrderBy(e => e.Name).Select(e => new PsychEnterpriseDto(e.Id, e.Name)).ToList();
    }

    public const int MaxReasonLength = 1000;
    public const int MaxLinkLength = 2000;
    public const int ListDefaultDays = 90;
    public const int MaxSummaryLength = 4000;
    public const int MaxHeldCount = 10000;
    public const int DashboardRows = 5;
    public const int UpcomingDays = 14;

    public async Task<IReadOnlyList<GroupEventDto>> List(DateTimeOffset? from, DateTimeOffset? to, string? status, string? kind, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        // Відстежуваний запит: у рядках списку — справжній xmin (Version), а не 0. Без from — останні ListDefaultDays днів і майбутні.
        var since = from ?? time.GetUtcNow().AddDays(-ListDefaultDays);
        var query = db.GroupEvents.Where(e => e.StartsAt >= since);
        if (to is { } t) query = query.Where(e => e.StartsAt < t);
        if (status is not null) query = query.Where(e => e.Status == status);
        if (kind is not null) query = query.Where(e => e.Kind == kind);
        var rows = await query.OrderBy(e => e.StartsAt).Take(500).ToListAsync(ct);
        var hosts = await HostNames(rows, ct);
        // Список карток без змісту учасників: посилання й причину скасування не розшифровуємо (вони — у картці).
        return rows.Select(e => ToDto(e, me, hosts, withSecrets: false)).ToList();
    }

    public async Task<GroupEventDto> Get(Guid id, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var e = await db.GroupEvents.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw PsychErrors.NotFound();
        if ((e.CanEdit(me) && (e.MeetingLinkProtected is not null || e.CancelledReasonProtected is not null))
            || (e.ManagesParticipants(me) && e.SummaryProtected is not null))
            await log.Write(me.Kind, AccessActions.View, AccessEntityTypes.GroupEvent, [id], ct);
        return ToDto(e, me, await HostNames([e], ct), withSecrets: true);
    }

    public async Task<GroupEventDto> Create(GroupEventRequest request, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        await Validate(request, ct);
        var e = new GroupEvent(request.Kind, request.Title.Trim());
        Apply(e, request);
        db.GroupEvents.Add(e);
        log.Add(me.Kind, AccessActions.Create, AccessEntityTypes.GroupEvent, [e.Id]);
        await db.SaveChangesAsync(ct);
        e.CreatedBy ??= me.Id;
        return ToDto(e, me, await HostNames([e], ct), withSecrets: true);
    }

    public async Task<GroupEventDto> Update(Guid id, GroupEventRequest request, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        await Validate(request, ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Блокування рядка: зменшення місткості не розминається з паралельним додаванням учасника.
        var e = await Lock(id, ct) ?? throw PsychErrors.NotFound();
        if (!e.CanEdit(me)) throw PsychErrors.NotFound();
        // Зміна ведучого відкриває список учасників: лише головний або той, хто вже керує учасниками (ведучий; для зовнішнього — автор).
        var hostChanged = request.HostStaffId != e.HostStaffId || (request.HostStaffId is null && e.HostStaffId is not null);
        if (hostChanged && !e.ManagesParticipants(me))
            throw new AppException("host_change_forbidden", "Змінити ведучого може головний психолог або чинний ведучий.", StatusCodes.Status403Forbidden);
        if (e.Status == GroupStatuses.Announced && request.StartsAt <= time.GetUtcNow())
            throw new AppException("group_in_past", "Анонсований захід не можна перенести в минуле.");
        if (request.Version is { } version) db.Entry(e).Property<uint>("xmin").OriginalValue = version;
        Apply(e, request);
        // Перенесення обрізає строки виданих пропозицій; збільшена місткість — вільні місця одразу пропонуються листу очікування (PR 4).
        // Зменшення нижче зайнятих (з пропозиціями) — 409 capacity_below_taken у SetCard.
        await waitlist.ClampOffers(e, ct);
        await waitlist.OfferFreeSeats(e, ct);
        log.Add(me.Kind, AccessActions.Update, AccessEntityTypes.GroupEvent, [id]);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return ToDto(e, me, await HostNames([e], ct), withSecrets: true);
    }

    public async Task<GroupEventDto> Copy(Guid id, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var source = await db.GroupEvents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw PsychErrors.NotFound();
        var copy = new GroupEvent(source.Kind, source.Title);
        // Копія — чернетка без учасників і без посилання (посилання прив'язане шифротекстом до свого заходу).
        copy.SetCard(source.Kind, source.Title, source.Description, source.Goal, source.HostStaffId, source.HostExternal, source.StartsAt,
            source.EndsAt, source.Format, source.Location, source.Capacity, source.AudienceEnterpriseIds, source.SelfRegistration,
            source.RegistrationClosesAt);
        db.GroupEvents.Add(copy);
        log.Add(me.Kind, AccessActions.Create, AccessEntityTypes.GroupEvent, [copy.Id]);
        await db.SaveChangesAsync(ct);
        return ToDto(copy, me, await HostNames([copy], ct), withSecrets: true);
    }

    public async Task<GroupEventDto> Announce(Guid id, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var e = await db.GroupEvents.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw PsychErrors.NotFound();
        if (!e.CanEdit(me)) throw PsychErrors.NotFound();
        if (e.StartsAt <= time.GetUtcNow())
            throw new AppException("group_in_past", "Захід уже почався: анонсувати його не можна.");
        e.Announce();
        log.Add(me.Kind, AccessActions.Update, AccessEntityTypes.GroupEvent, [id]);
        await db.SaveChangesAsync(ct);
        return ToDto(e, me, await HostNames([e], ct), withSecrets: true);
    }

    public async Task<GroupEventDto> Cancel(Guid id, CancelGroupEventRequest request, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var reason = request.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length > MaxReasonLength)
            throw new AppException("reason_required", $"Вкажіть причину скасування (до {MaxReasonLength} символів).");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var e = await Lock(id, ct) ?? throw PsychErrors.NotFound();
        if (!e.CanEdit(me)) throw PsychErrors.NotFound();
        if (request.Version is { } version) db.Entry(e).Property<uint>("xmin").OriginalValue = version;
        e.Cancel(crypto.Protect("group_event", e.Id, "cancelled_reason", reason), time.GetUtcNow());
        // Сигнал кожному учасникові (зареєстрованим, з пропозицією й з листа очікування) окремою подією з випадковим рознесенням доставки
        // в межах psych.groups.cancel-spread-minutes: у notify не з'являється пачка одного часу. Статуси участі не змінюються.
        var spread = TimeSpan.FromMinutes(await settings.GroupsCancelSpreadMinutes(ct));
        var active = await db.GroupParticipants.Where(p => p.EventId == e.Id && (p.Status == GroupParticipantStatuses.Registered
            || p.Status == GroupParticipantStatuses.Offered || p.Status == GroupParticipantStatuses.Waitlisted)).ToListAsync(ct);
        foreach (var p in active)
        {
            // Пропозиції знімаються в тій самій транзакції: місце скасованого заходу прийняти не можна.
            if (p.Status == GroupParticipantStatuses.Offered)
            {
                p.Cancel();
                e.ReleaseSeat();
            }
            p.RaiseEventCancelled(TimeSpan.FromSeconds(Random.Shared.NextDouble() * spread.TotalSeconds));
        }
        log.Add(me.Kind, AccessActions.Cancel, AccessEntityTypes.GroupEvent, [id]);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return ToDto(e, me, await HostNames([e], ct), withSecrets: true);
    }

    public async Task<IReadOnlyList<GroupParticipantDto>> Participants(Guid id, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var e = await ManagedEvent(id, me, ct);
        // Спершу учасники з місцем (за часом додавання), потім лист очікування за порядком у черзі.
        var rows = (await db.GroupParticipants.AsNoTracking().Where(p => p.EventId == e.Id && p.Status != GroupParticipantStatuses.Cancelled)
            .ToListAsync(ct)).OrderBy(p => p.Status == GroupParticipantStatuses.Waitlisted).ThenBy(p => p.WaitlistSeq ?? 0).ThenBy(p => p.CreatedAt).ToList();
        var positions = rows.Where(p => p.Status == GroupParticipantStatuses.Waitlisted).Select((p, i) => (p.Id, Pos: i + 1)).ToDictionary(x => x.Id, x => x.Pos);
        // Fail-closed: журнал (з id учасників) зберігається до розшифрування клієнтів.
        await log.Write(me.Kind, AccessActions.List, AccessEntityTypes.GroupParticipant, rows.Select(r => r.Id).Append(e.Id), ct);
        var ids = rows.Select(r => r.ClientId).Distinct().ToList();
        var clientRows = await db.Clients.AsNoTracking().Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, ct);
        var onDemand = await clients.NamesOnDemand(ct);
        return rows.Select(r => ToDto(r, clients.Describe(clientRows[r.ClientId], onDemand)) with
        {
            WaitlistPosition = positions.TryGetValue(r.Id, out var pos) ? pos : null
        }).ToList();
    }

    public async Task<GroupParticipantDto> AddParticipant(Guid id, AddGroupParticipantRequest request, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var sources = new[] { request.ClientId is not null, request.PersonId is not null, request.ManualClient is not null };
        if (sources.Count(s => s) != 1) throw PsychErrors.Invalid("Вкажіть рівно одне з: clientId, personId, manualClient.");
        var consent = await settings.ConsentVersion(ct);

        // Блокування заходу й усі перевірки — до створення клієнта, а новий клієнт зберігається в тій самій транзакції, що й учасник:
        // відмова (group_full, participant_exists, гонка) не лишає в psych.client рядка з ПІБ.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var e = await Lock(id, ct) ?? throw PsychErrors.NotFound();
        if (!e.ManagesParticipants(me)) throw PsychErrors.NotFound();
        e.EnsureOpen();
        if (!request.ConsentGiven)
            throw new AppException("consent_required", "Позначте, що учасник дав згоду на участь і обробку даних.");
        if (!e.HasFreeSeat) throw new AppException("group_full", "Вільних місць немає.", StatusCodes.Status409Conflict);

        Client client;
        if (request.ClientId is { } clientId)
            client = await db.Clients.FirstOrDefaultAsync(c => c.Id == clientId, ct) ?? throw PsychErrors.NotFound();
        else if (request.PersonId is { } personId)
            client = await clients.EnsureForPerson(personId, consent, ct, save: false);
        else
            client = await clients.CreateManual(request.ManualClient!, consent, ct, save: false);

        var participant = db.Entry(client).State == EntityState.Added
            ? null
            : await db.GroupParticipants.FirstOrDefaultAsync(p => p.EventId == e.Id && p.ClientId == client.Id, ct);
        if (participant is { TakesSeat: true } or { Status: GroupParticipantStatuses.Waitlisted })
            throw new AppException("participant_exists", "Цю людину вже додано до заходу.", StatusCodes.Status409Conflict);
        e.TakeSeat();
        if (participant is null)
        {
            participant = new GroupParticipant(e.Id, client.Id, GroupParticipantSources.Staff, consent, ConsentSources.Psychologist);
            db.GroupParticipants.Add(participant);
        }
        else participant.Reactivate(GroupParticipantSources.Staff, consent, ConsentSources.Psychologist);
        client.Touch(time.GetUtcNow());
        log.Add(me.Kind, AccessActions.Create, AccessEntityTypes.GroupParticipant, [participant.Id, e.Id]);
        try { await db.SaveChangesAsync(ct); }
        catch (Exception ex) when (PsychErrors.IsUnique(ex, PsychDbContext.GroupParticipantIndex))
        {
            throw new AppException("participant_exists", "Цю людину вже додано до заходу.", StatusCodes.Status409Conflict);
        }
        catch (Exception ex) when (PsychErrors.IsUnique(ex))
        {
            // Того самого працівника Org саме зараз заводять як клієнта в іншому запиті: транзакція відкочується повністю.
            throw new AppException("client_busy", "Цього працівника саме додають в іншому вікні. Спробуйте ще раз.", StatusCodes.Status409Conflict);
        }
        await tx.CommitAsync(ct);
        return ToDto(participant, clients.Describe(client, await clients.NamesOnDemand(ct)));
    }

    public async Task RemoveParticipant(Guid id, Guid participantId, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        await ManagedEvent(id, me, ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var e = await Lock(id, ct) ?? throw PsychErrors.NotFound();
        e.EnsureOpen();
        var participant = await db.GroupParticipants.FirstOrDefaultAsync(p => p.Id == participantId && p.EventId == id, ct)
            ?? throw PsychErrors.NotFound();
        if (participant.Status == GroupParticipantStatuses.Cancelled) throw PsychErrors.NotFound();
        var freed = participant.TakesSeat;
        if (freed) e.ReleaseSeat();
        participant.Cancel();
        if (freed) await waitlist.OfferFreeSeats(e, ct);
        log.Add(me.Kind, AccessActions.Delete, AccessEntityTypes.GroupParticipant, [participant.Id, e.Id]);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>
    /// Відвідування й підсумок: ведучий (для зовнішнього — автор) і головний, не раніше <c>starts_at</c>; захід переходить у <c>held</c>.
    /// Під блокуванням рядка заходу: позначки не розминаються з додаванням чи прибиранням учасника; <c>taken</c> не змінюється
    /// («був» і «не був» займають місце). Журнал — id позначених учасників і заходу.
    /// </summary>
    public async Task<GroupEventDto> Attendance(Guid id, GroupAttendanceRequest request, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var items = request.Items ?? [];
        if (items.Count > MaxHeldCount) throw PsychErrors.Invalid("Забагато позначок.");
        if (items.Select(i => i.ParticipantId).Distinct().Count() != items.Count) throw PsychErrors.Invalid("Учасник позначений двічі.");
        if (request.HeldCount is { } hc && (hc < 0 || hc > MaxHeldCount)) throw PsychErrors.Invalid($"Фактична кількість — від 0 до {MaxHeldCount}.");
        var summary = Blank(request.Summary);
        if (summary is { Length: > MaxSummaryLength }) throw PsychErrors.Invalid($"Нотатка — до {MaxSummaryLength} символів.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var e = await Lock(id, ct) ?? throw PsychErrors.NotFound();
        if (!e.ManagesParticipants(me)) throw PsychErrors.NotFound();
        if (e.Status == GroupStatuses.Cancelled)
            throw new AppException("group_closed", "Захід скасовано: підсумок не зберігається.", StatusCodes.Status409Conflict);
        // Після відкриття вікна опитування відвідування не змінюється: інакше зміна «був» між голосами звужує коло авторів (ADR-0027).
        if (e.FeedbackClosesAt is not null)
            throw new AppException("feedback_started", "Опитування вже відкрито: відвідування змінити не можна.", StatusCodes.Status409Conflict);
        if (time.GetUtcNow() < e.StartsAt)
            throw new AppException("group_not_started", "Захід ще не почався: відвідування позначається після початку.");
        if (e.Status == GroupStatuses.Held && request.Version is null)
            throw new AppException("concurrency", "Підсумок уже збережено: оновіть картку й повторіть.", StatusCodes.Status409Conflict);
        // Явне порівняння з xmin заблокованого рядка: якщо змінено лише позначки учасників, UPDATE заходу може не піти, і перевірка
        // EF не спрацювала б — застаріла версія мовчки перезаписала б чужі позначки.
        if (request.Version is { } version && version != db.Entry(e).Property<uint>("xmin").CurrentValue)
            throw new AppException("concurrency", "Захід змінено в іншому вікні: оновіть картку й повторіть.", StatusCodes.Status409Conflict);

        var ids = items.Select(i => i.ParticipantId).ToList();
        var rows = await db.GroupParticipants.Where(p => p.EventId == e.Id && ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        foreach (var item in items)
        {
            if (!rows.TryGetValue(item.ParticipantId, out var p) || !p.CanMarkAttendance)
                throw PsychErrors.Invalid("Позначати можна лише учасників цього заходу з місцем.");
            p.MarkAttendance(item.Attended);
        }
        var attended = await db.GroupParticipants.CountAsync(p => p.EventId == e.Id && p.Status == GroupParticipantStatuses.Attended && !ids.Contains(p.Id), ct)
                       + items.Count(i => i.Attended);
        if (request.HeldCount is { } count && count < attended)
            throw new AppException("held_count_below_attended", $"Фактична кількість не може бути меншою за позначених «був» ({attended}).");
        e.MarkHeld(request.HeldCount ?? attended, crypto.ProtectOrNull("group_event", e.Id, "summary", summary));
        log.Add(me.Kind, AccessActions.Update, AccessEntityTypes.GroupParticipant, ids.Append(e.Id));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return ToDto(e, me, await HostNames([e], ct), withSecrets: true);
    }

    /// <summary>
    /// Плитки головної: найближчі заходи (до <see cref="UpcomingDays"/> днів) і заходи без підсумку — закінчились, не проведені й не скасовані.
    /// Статуси автоматично не змінюються; <c>Overdue</c> — понад <c>psych.booking.auto-no-show-days</c> після кінця.
    /// </summary>
    public async Task<GroupDashboardDto> Dashboard(Staff me, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var overdueBefore = now.AddDays(-await settings.AutoNoShowDays(ct));
        var mine = db.GroupEvents.AsNoTracking();
        if (!me.IsLead)
            mine = mine.Where(e => e.HostStaffId == me.Id || (e.HostStaffId == null && e.CreatedBy == me.Id));
        var upcoming = await mine.Where(e => (e.Status == GroupStatuses.Draft || e.Status == GroupStatuses.Announced) && e.EndsAt >= now && e.StartsAt < now.AddDays(UpcomingDays))
            .OrderBy(e => e.StartsAt).Take(DashboardRows).ToListAsync(ct);
        var pending = mine.Where(e => (e.Status == GroupStatuses.Draft || e.Status == GroupStatuses.Announced) && e.EndsAt < now);
        var pendingRows = await pending.OrderBy(e => e.EndsAt).Take(DashboardRows).ToListAsync(ct);
        var count = await pending.CountAsync(ct);
        GroupDashboardItemDto Row(GroupEvent e) =>
            new(e.Id, e.Kind, e.Title, e.StartsAt, e.EndsAt, e.Format, e.Capacity, e.Taken, e.Status, e.EndsAt < now && e.EndsAt < overdueBefore);
        return new GroupDashboardDto(upcoming.Select(Row).ToList(), pendingRows.Select(Row).ToList(), count);
    }

    private async Task<GroupEvent> ManagedEvent(Guid id, Staff me, CancellationToken ct)
    {
        var e = await db.GroupEvents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw PsychErrors.NotFound();
        // Чужий захід для учасників — 404, як і неіснуючий: сам факт списку не розкривається.
        return e.ManagesParticipants(me) ? e : throw PsychErrors.NotFound();
    }

    /// <summary>Блокує рядок заходу до кінця транзакції: серіалізує зміну <c>taken</c> і місткості.</summary>
    private Task<GroupEvent?> Lock(Guid id, CancellationToken ct) =>
        db.GroupEvents.FromSql($"select g.*, g.xmin from psych.group_event g where id = {id} for update").FirstOrDefaultAsync(ct);

    private async Task Validate(GroupEventRequest r, CancellationToken ct)
    {
        if (!GroupKinds.All.Contains(r.Kind)) throw PsychErrors.Invalid("Невідомий вид заходу.");
        if (string.IsNullOrWhiteSpace(r.Title) || r.Title.Trim().Length > 200) throw PsychErrors.Invalid("Вкажіть назву (до 200 символів).");
        if (r.Description is { Length: > 4000 }) throw PsychErrors.Invalid("Опис — до 4000 символів.");
        if (r.Goal is { Length: > 1000 }) throw PsychErrors.Invalid("Мета — до 1000 символів.");
        if (!GroupFormats.All.Contains(r.Format)) throw PsychErrors.Invalid("Формат: in_person або online.");
        if (r.Location is { Length: > 300 }) throw PsychErrors.Invalid("Місце — до 300 символів.");
        if (r.MeetingLink is { Length: > MaxLinkLength }) throw PsychErrors.Invalid($"Посилання — до {MaxLinkLength} символів.");
        if (r.EndsAt <= r.StartsAt) throw PsychErrors.Invalid("Кінець заходу має бути пізніше за початок.");
        if (r.EndsAt - r.StartsAt > TimeSpan.FromHours(24)) throw PsychErrors.Invalid("Захід триває не довше доби.");
        if (r.RegistrationClosesAt is { } closes && closes > r.StartsAt) throw PsychErrors.Invalid("Реєстрація закривається не пізніше за початок.");
        if (r.HostStaffId is null == string.IsNullOrWhiteSpace(r.HostExternal))
            throw PsychErrors.Invalid("Вкажіть ведучого: психолога служби або зовнішнього ведучого.");
        if (r.HostExternal is { Length: > 200 }) throw PsychErrors.Invalid("Зовнішній ведучий — до 200 символів.");
        if (r.HostStaffId is { } host && !await db.Staff.AsNoTracking().AnyAsync(s => s.Id == host && s.Active, ct))
            throw PsychErrors.Invalid("Ведучого немає серед активних психологів служби.");
        if (r.Capacity is { } c)
        {
            var max = await settings.GroupsMaxCapacity(ct);
            if (c < 1 || c > max) throw PsychErrors.Invalid($"Місткість — від 1 до {max}.");
        }
        if (r.AudienceEnterpriseIds is { Count: > 200 }) throw PsychErrors.Invalid("Забагато підприємств в аудиторії.");
    }

    private void Apply(GroupEvent e, GroupEventRequest r)
    {
        e.SetCard(r.Kind, r.Title.Trim(), Blank(r.Description), Blank(r.Goal), r.HostStaffId, r.HostStaffId is null ? r.HostExternal!.Trim() : null,
            r.StartsAt, r.EndsAt, r.Format, Blank(r.Location), r.Capacity, r.AudienceEnterpriseIds ?? [], r.SelfRegistration, r.RegistrationClosesAt);
        e.SetMeetingLink(crypto.ProtectOrNull("group_event", e.Id, "meeting_link", Blank(r.MeetingLink)));
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private async Task<Dictionary<Guid, string>> HostNames(IEnumerable<GroupEvent> rows, CancellationToken ct)
    {
        var ids = rows.Where(r => r.HostStaffId is not null).Select(r => r.HostStaffId!.Value).Distinct().ToList();
        return await db.Staff.AsNoTracking().Where(s => ids.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.DisplayName, ct);
    }

    private GroupEventDto ToDto(GroupEvent e, Staff me, Dictionary<Guid, string> hosts, bool withSecrets)
    {
        var secrets = withSecrets && e.CanEdit(me);
        return new GroupEventDto(e.Id, e.Kind, e.Title, e.Description, e.Goal, e.HostStaffId,
            e.HostStaffId is { } h ? hosts.GetValueOrDefault(h) : null, e.HostExternal, e.StartsAt, e.EndsAt, e.Format, e.Location,
            secrets ? crypto.UnprotectOrNull("group_event", e.Id, "meeting_link", e.MeetingLinkProtected) : null,
            e.Capacity, e.Taken, e.AudienceEnterpriseIds, e.SelfRegistration, e.RegistrationClosesAt, e.Status,
            secrets ? crypto.UnprotectOrNull("group_event", e.Id, "cancelled_reason", e.CancelledReasonProtected) : null,
            e.CancelledAt, e.CanEdit(me), e.ManagesParticipants(me), db.Entry(e).State == EntityState.Detached ? 0 : db.Entry(e).Property<uint>("xmin").CurrentValue,
            e.HeldCount,
            withSecrets && e.ManagesParticipants(me) ? crypto.UnprotectOrNull("group_event", e.Id, "summary", e.SummaryProtected) : null,
            e.FeedbackClosesAt, e.FeedbackClosedAt);
    }

    private static GroupParticipantDto ToDto(GroupParticipant p, ClientView client) =>
        new(p.Id, client, p.Status, p.Source, p.ConsentVersion, p.ConsentSource, p.CreatedAt, null, p.OfferExpiresAt);
}
