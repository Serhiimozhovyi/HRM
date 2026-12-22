using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Psychology.Domain;
using Hrm.Modules.Psychology.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Psychology.Application;

public sealed record CreateConsultationRequest(
    Guid? BookingId, Guid? ClientId, Guid? PersonId, ManualClientRequest? ManualClient, DateTimeOffset? StartsAt, string? Format);

public sealed record UpdateConsultationRequest(
    DateTimeOffset? StartsAt, string? Format, string? VisitType, string? Category, string? TopicCode, string? VeteranStage, int? DurationMin, uint Version, IReadOnlyList<string>? TopicCodes = null);

public sealed record NotesRequest(string? Notes, uint? Version);

/// <summary>Читання нотаток: причина (≥ 10 символів) обов'язкова лише головному для чужої картки; передається в тілі, не в URL.</summary>
public sealed record ReadNotesRequest(string? Reason);

public sealed record ConsultationDto(
    Guid Id, Guid? BookingId, ClientView Client, Guid StaffId, string StaffName, DateOnly HeldOn, DateTimeOffset StartsAt, string Format,
    string VisitType, string Category, string? TopicCode, string? VeteranStage, int? DurationMin, string Status, bool HasNotes,
    bool IsMine, uint Version, IReadOnlyList<string> TopicCodes);

public sealed record ConsultationCardDto(ConsultationDto Consultation, IReadOnlyList<string> Viewers);

public sealed record NotesDto(string? Notes, string? Request);

/// <summary>Рядок списку. Із тоглом <c>psych.names-on-demand</c> <c>ClientName</c> — <c>null</c> (є <c>ClientCode</c>), а список містить лише власні консультації.</summary>
public sealed record ConsultationListItemDto(
    Guid Id, Guid ClientId, string? ClientName, Guid StaffId, string StaffName, DateOnly HeldOn, string Format, string VisitType,
    string? TopicCode, string Status, bool IsMine, long ClientCode = 0, IReadOnlyList<string>? TopicCodes = null);

public sealed record ClientHistoryDto(ClientView Client, IReadOnlyList<ConsultationHistoryItemDto> Consultations);

/// <summary><c>TopicCode</c> — перша тема (перехідне поле один реліз), <c>TopicCodes</c> — усі теми за порядком класифікатора.</summary>
public sealed record ConsultationHistoryItemDto(
    Guid Id, DateOnly HeldOn, string VisitType, string? VeteranStage, string? TopicCode, string Format, string Status, IReadOnlyList<string> TopicCodes);

/// <summary>Тема класифікатора. Неактивні (<c>Active = false</c>) потрібні для підписів і фільтра старих карток; вибрати їх у картці не можна.</summary>
public sealed record TopicDto(string Code, string Title, bool Active);

public sealed record EmployeeHitDto(Guid PersonId, string FullName, string? Enterprise, string? Department, string? Position);

/// <summary>Картка консультації: нотатки — лише автор і головний психолог (з причиною); кожен перегляд, зміна й пошук — у psych.access_log.</summary>
public sealed class ConsultationService(
    PsychDbContext db, PsychGate gate, ClientService clients, PsychCrypto crypto, PsychAccessLogger log, PsychSettings settings,
    IEmployeeDirectory org, TimeProvider time)
{
    public const int MinReasonLength = 10;
    public const int MaxNotesLength = 20000;

    public async Task<IReadOnlyList<EmployeeHitDto>> SearchOrg(string? query, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        if (query is null || query.Trim().Length < 3) throw new AppException("query_too_short", "Запит — щонайменше 3 символи.");
        var hits = await org.Search(query, 20, ct);
        // Текст запиту в журнал не потрапляє (він міг би містити ім'я), лише факт пошуку.
        await log.Write(me.Kind, AccessActions.SearchOrg, AccessEntityTypes.Org, [], ct);
        return hits.Select(h => new EmployeeHitDto(h.PersonId, h.FullName, h.EnterpriseName, h.DepartmentName, h.PositionName)).ToList();
    }

    public async Task<IReadOnlyList<TopicDto>> Topics(CancellationToken ct)
    {
        await gate.RequireStaff(ct);
        return await db.Topics.AsNoTracking().OrderBy(t => t.Sort).Select(t => new TopicDto(t.Code, t.Title, t.Active)).ToListAsync(ct);
    }

    public async Task<ConsultationDto> Create(CreateConsultationRequest request, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var sources = new[] { request.BookingId is not null, request.ClientId is not null, request.PersonId is not null, request.ManualClient is not null };
        if (sources.Count(s => s) != 1) throw PsychErrors.Invalid("Вкажіть рівно одне з: bookingId, clientId, personId, manualClient.");
        // Дата звернення без запису — до створення клієнта: невалідний запит не лишає «осиротілого» клієнта.
        if (request.BookingId is null && request.StartsAt is { } manualStart) await EnsureHeldOn(manualStart, null, ct);
        var consent = await settings.ConsentVersion(ct);
        var now = time.GetUtcNow();

        Booking? booking = null;
        Client client;
        if (request.BookingId is { } bookingId)
        {
            booking = await db.Bookings.FirstOrDefaultAsync(b => b.Id == bookingId, ct) ?? throw PsychErrors.NotFound();
            // Картку за записом відкриває лише психолог цього запису (і стає її автором — бачить опис запиту клієнта).
            // Головний теж не відкриває картку за записом колеги: інакше він отримав би авторські права на нотатки й опис без
            // причини в журналі. Звернення без запису — через clientId/personId.
            if (booking.StaffId != me.Id) throw PsychErrors.NotFound();
            if (booking.Status is not (BookingStatuses.Booked or BookingStatuses.Held))
                throw new AppException("booking_not_active", "За цим записом картку відкрити не можна.", StatusCodes.Status409Conflict);
            if (await db.Consultations.AnyAsync(c => c.BookingId == bookingId, ct))
                throw new AppException("consultation_exists", "Картку за цим записом уже відкрито.", StatusCodes.Status409Conflict);
            client = await db.Clients.FirstAsync(c => c.Id == booking.ClientId, ct);
        }
        else if (request.ClientId is { } clientId)
            client = await db.Clients.FirstOrDefaultAsync(c => c.Id == clientId, ct) ?? throw PsychErrors.NotFound();
        else if (request.PersonId is { } personId)
            client = await clients.EnsureForPerson(personId, consent, ct);
        else
            client = await clients.CreateManual(request.ManualClient!, consent, ct);

        var startsAt = booking?.StartsAt ?? request.StartsAt ?? now;
        var format = booking?.Format ?? request.Format ?? Formats.InPerson;
        if (!Formats.IsValid(format)) throw PsychErrors.Invalid("Невідомий формат.");
        var hasFinal = await db.Consultations.AnyAsync(c => c.ClientId == client.Id && c.Status == ConsultationStatuses.Final, ct);
        var consultation = new Consultation(booking?.Id, client.Id, me.Id, BookingRules.KyivDate(startsAt), startsAt, format,
            BookingRules.DefaultVisitType(hasFinal), client.Category, client.EnterpriseId);
        db.Consultations.Add(consultation);
        booking?.MarkHeld();
        client.Touch(now);
        log.Add(me.Kind, AccessActions.Create, AccessEntityTypes.Consultation, [consultation.Id]);
        try { await db.SaveChangesAsync(ct); }
        catch (Exception ex) when (PsychErrors.IsUnique(ex))
        {
            throw new AppException("consultation_exists", "Картку за цим записом уже відкрито.", StatusCodes.Status409Conflict);
        }
        return await ToDto(consultation, me, ct);
    }

    public async Task<ConsultationCardDto> Get(Guid id, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        // Відстежуваний запит: версія рядка (xmin) для оптимістичної перевірки береться з відстеження.
        var consultation = await db.Consultations.FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw PsychErrors.NotFound();
        var onDemand = await clients.NamesOnDemand(ct);
        // З тоглом психолог бачить лише свої консультації й за прямим посиланням; головний — будь-яку (нотатки чужих — лише з причиною).
        if (onDemand && consultation.StaffId != me.Id && !me.IsLead) throw PsychErrors.NotFound();
        // Fail-closed: журнал зберігається до розшифрування імені клієнта.
        await log.Write(me.Kind, AccessActions.View, AccessEntityTypes.Consultation, [id], ct);
        var dto = await ToDto(consultation, me, ct);
        var viewers = await db.Staff.AsNoTracking().Where(s => s.Active).OrderBy(s => s.DisplayName).Select(s => s.DisplayName).ToListAsync(ct);
        return new ConsultationCardDto(dto, viewers);
    }

    public async Task<IReadOnlyList<ConsultationListItemDto>> List(
        DateOnly? from, DateOnly? to, string? status, string? topic, Guid? staffId, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var onDemand = await clients.NamesOnDemand(ct);
        var query = db.Consultations.AsNoTracking().AsQueryable();
        if (from is { } f) query = query.Where(c => c.HeldOn >= f);
        if (to is { } t) query = query.Where(c => c.HeldOn <= t);
        if (status is not null) query = query.Where(c => c.Status == status);
        if (topic is not null) query = query.Where(c => db.ConsultationTopics.Any(t => t.ConsultationId == c.Id && t.TopicCode == topic));
        if (staffId is { } s) query = query.Where(c => c.StaffId == s);
        // З тоглом список звичайного психолога — лише власні консультації (Q-122). Головний бачить усі, як і за прямим посиланням,
        // розкладом та історією; імена клієнтів однаково приховані.
        if (onDemand && !me.IsLead) query = query.Where(c => c.StaffId == me.Id);
        var rows = await query.OrderByDescending(c => c.HeldOn).ThenByDescending(c => c.StartsAt).Take(200).ToListAsync(ct);
        // Fail-closed: журнал зберігається до розшифрування імен клієнтів.
        if (rows.Count > 0) await log.Write(me.Kind, AccessActions.List, AccessEntityTypes.Consultation, rows.Select(r => r.Id), ct);
        var clientRows = await ClientsOf(rows.Select(r => r.ClientId), ct);
        var staffNames = await StaffNames(rows.Select(r => r.StaffId), ct);
        var topics = await TopicsOf(rows.Select(r => r.Id), ct);
        return rows.Select(r =>
        {
            var client = clients.Describe(clientRows[r.ClientId], onDemand);
            var codes = topics.GetValueOrDefault(r.Id, []);
            return new ConsultationListItemDto(r.Id, r.ClientId, client.FullName, r.StaffId, staffNames.GetValueOrDefault(r.StaffId, ""), r.HeldOn,
                r.Format, r.VisitType, codes.FirstOrDefault(), r.Status, r.StaffId == me.Id, client.Code, codes);
        }).ToList();
    }

    public async Task<ConsultationDto> Update(Guid id, UpdateConsultationRequest request, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var c = await db.Consultations.Include(x => x.Topics).FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw PsychErrors.NotFound();
        if (c.StaffId != me.Id && !me.IsLead) throw PsychErrors.NotFound();
        c.EnsureDraft();

        var startsAt = request.StartsAt ?? c.StartsAt;
        var format = request.Format ?? c.Format;
        var visitType = request.VisitType ?? c.VisitType;
        var category = request.Category ?? c.Category;
        if (!Formats.IsValid(format)) throw PsychErrors.Invalid("Невідомий формат.");
        if (visitType is not (VisitTypes.Primary or VisitTypes.Repeat)) throw PsychErrors.Invalid("Тип звернення: primary або repeat.");
        if (category is not (ClientCategories.Employee or ClientCategories.Veteran)) throw PsychErrors.Invalid("Категорія: employee або veteran.");
        // topicCodes — новий контракт; старе topicCode приймається один реліз як масив з одного елемента (TDD R-PS, PR 1).
        // Старий клієнт повертає свою єдину відому тему: якщо вона вже є в картці, решту тем не втрачаємо.
        var topicCodes = request.TopicCodes
            ?? (request.TopicCode is { } single && c.Topics.All(t => t.TopicCode != single) ? [single] : null);
        if (topicCodes is not null) topicCodes = await CheckTopics(topicCodes, c, ct);
        if (request.VeteranStage is { } stage && !VeteranStages.All.Contains(stage)) throw PsychErrors.Invalid("Невідомий етап шляху ветерана.");
        if (request.VeteranStage is not null && category != ClientCategories.Veteran) throw PsychErrors.Invalid("Етап шляху вказується лише для ветерана.");
        if (request.DurationMin is < 1 or > 600) throw PsychErrors.Invalid("Тривалість — від 1 до 600 хвилин.");
        if (request.StartsAt is { } changed && changed != c.StartsAt) await EnsureHeldOn(changed, c.BookingId, ct);

        db.Entry(c).Property<uint>("xmin").OriginalValue = request.Version;
        var firstTopic = c.TopicCode;
        if (topicCodes is not null && c.SetTopics(topicCodes)) MarkTopicsChanged(c, firstTopic);
        c.UpdateMeta(BookingRules.KyivDate(startsAt), startsAt, format, visitType, category,
            request.VeteranStage ?? c.VeteranStage, request.DurationMin ?? c.DurationMin);
        log.Add(me.Kind, AccessActions.Update, AccessEntityTypes.Consultation, [id]);
        await db.SaveChangesAsync(ct);
        return await ToDto(c, me, ct);
    }

    public async Task<NotesDto> GetNotes(Guid id, string? reason, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var c = await db.Consultations.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw PsychErrors.NotFound();
        string? loggedReason = null;
        if (c.StaffId != me.Id)
        {
            // Чужі нотатки — лише головному й лише з причиною (≥ 10 символів), яка йде в журнал.
            if (!me.IsLead) throw PsychErrors.NotFound();
            loggedReason = reason?.Trim();
            if (loggedReason is null || loggedReason.Length < MinReasonLength)
                throw new AppException("reason_required", $"Вкажіть причину перегляду (щонайменше {MinReasonLength} символів).");
        }
        // Fail-closed: журнал зберігається до розшифрування нотаток; збій журналу — 503 access_log_unavailable без тексту.
        await log.Write(me.Kind, AccessActions.ViewNotes, AccessEntityTypes.Consultation, [id], ct, loggedReason);
        var request = c.BookingId is { } bookingId
            ? await db.Bookings.AsNoTracking().Where(b => b.Id == bookingId).Select(b => b.RequestProtected).FirstOrDefaultAsync(ct)
            : null;
        return new NotesDto(
            crypto.UnprotectOrNull("consultation", c.Id, "notes", c.NotesProtected),
            c.BookingId is { } bid ? crypto.UnprotectOrNull("booking", bid, "request", request) : null);
    }

    public async Task SetNotes(Guid id, NotesRequest request, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var c = await db.Consultations.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw PsychErrors.NotFound();
        if (c.StaffId != me.Id) throw PsychErrors.NotFound();
        if (request.Notes is { Length: > MaxNotesLength }) throw PsychErrors.Invalid($"Нотатки — до {MaxNotesLength} символів.");
        if (request.Version is { } version) db.Entry(c).Property<uint>("xmin").OriginalValue = version;
        c.SetNotes(crypto.ProtectOrNull("consultation", c.Id, "notes", request.Notes));
        log.Add(me.Kind, AccessActions.Update, AccessEntityTypes.Consultation, [id]);
        await db.SaveChangesAsync(ct);
    }

    public async Task<ConsultationDto> Finalize(Guid id, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var c = await db.Consultations.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw PsychErrors.NotFound();
        if (c.StaffId != me.Id) throw PsychErrors.NotFound();
        c.Complete();
        log.Add(me.Kind, AccessActions.Update, AccessEntityTypes.Consultation, [id]);
        await db.SaveChangesAsync(ct);
        return await ToDto(c, me, ct);
    }

    public async Task<ClientHistoryDto> ClientHistory(Guid clientId, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var client = await db.Clients.AsNoTracking().FirstOrDefaultAsync(c => c.Id == clientId, ct) ?? throw PsychErrors.NotFound();
        var onDemand = await clients.NamesOnDemand(ct);
        if (onDemand && !await HasRelation(me, clientId, ct)) throw PsychErrors.NotFound();
        var rows = await db.Consultations.AsNoTracking().Where(c => c.ClientId == clientId).OrderByDescending(c => c.HeldOn).ToListAsync(ct);
        await log.Write(me.Kind, AccessActions.View, AccessEntityTypes.Client, [clientId], ct);
        // З psych.names-on-demand чужа картка за посиланням — 404 (Q-122), тож і в історії спільного клієнта звичайний психолог бачить тему й
        // етап ветерана лише своїх консультацій; про консультації колег — дата, тип (первинне/повторне), формат і статус. Головний — усе.
        // Те саме для всіх тем картки: чужі теми не завантажуються взагалі.
        var hideForeign = onDemand && !me.IsLead;
        var topics = await TopicsOf(rows.Where(r => !hideForeign || r.StaffId == me.Id).Select(r => r.Id), ct);
        return new ClientHistoryDto(clients.Describe(client, onDemand),
            rows.Select(r => hideForeign && r.StaffId != me.Id
                ? new ConsultationHistoryItemDto(r.Id, r.HeldOn, r.VisitType, null, null, r.Format, r.Status, [])
                : new ConsultationHistoryItemDto(r.Id, r.HeldOn, r.VisitType, r.VeteranStage, topics.GetValueOrDefault(r.Id, []).FirstOrDefault(),
                    r.Format, r.Status, topics.GetValueOrDefault(r.Id, []))).ToList());
    }

    /// <summary>
    /// Ім'я клієнта окремим запитом (<c>psych.names-on-demand</c>). Відкрити може психолог, у якого з клієнтом є запис чи консультація, і
    /// головний; іншим — 404. Рядок <c>view_name</c> зберігається до розшифрування (збій — 503 <c>access_log_unavailable</c> без імені).
    /// </summary>
    public async Task<PsychClientNameDto> ReadName(Guid clientId, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var client = await db.Clients.AsNoTracking().FirstOrDefaultAsync(c => c.Id == clientId, ct) ?? throw PsychErrors.NotFound();
        if (!await HasRelation(me, clientId, ct)) throw PsychErrors.NotFound();
        await log.Write(me.Kind, AccessActions.ViewName, AccessEntityTypes.Client, [clientId], ct);
        return clients.Name(client);
    }

    private async Task<bool> HasRelation(Staff me, Guid clientId, CancellationToken ct) =>
        me.IsLead
        || await db.Consultations.AsNoTracking().AnyAsync(c => c.ClientId == clientId && c.StaffId == me.Id, ct)
        || await db.Bookings.AsNoTracking().AnyAsync(b => b.ClientId == clientId && b.StaffId == me.Id, ct);

    /// <summary>
    /// Дата консультації не в майбутньому (за Києвом) і, якщо є запис, не далі ніж ±1 день від його дати: від <c>held_on</c>
    /// рахується ретенція, тож дата в майбутньому продовжила б зберігання картки поза строк.
    /// </summary>
    private async Task EnsureHeldOn(DateTimeOffset startsAt, Guid? bookingId, CancellationToken ct)
    {
        var heldOn = BookingRules.KyivDate(startsAt);
        if (heldOn > BookingRules.KyivDate(time.GetUtcNow()))
            throw new AppException("held_on_in_future", "Дата консультації не може бути в майбутньому.");
        if (bookingId is { } id
            && await db.Bookings.AsNoTracking().Where(b => b.Id == id).Select(b => (DateTimeOffset?)b.StartsAt).FirstOrDefaultAsync(ct) is { } bookedAt
            && Math.Abs(heldOn.DayNumber - BookingRules.KyivDate(bookedAt).DayNumber) > 1)
            throw new AppException("held_on_far_from_booking", "Дата консультації має збігатися з датою запису (±1 день).");
    }

    private async Task<ConsultationDto> ToDto(Consultation c, Staff me, CancellationToken ct)
    {
        var client = await db.Clients.AsNoTracking().FirstAsync(x => x.Id == c.ClientId, ct);
        var staffName = await db.Staff.AsNoTracking().Where(s => s.Id == c.StaffId).Select(s => s.DisplayName).FirstAsync(ct);
        var codes = (await TopicsOf([c.Id], ct)).GetValueOrDefault(c.Id, []);
        return new ConsultationDto(c.Id, c.BookingId, clients.Describe(client, await clients.NamesOnDemand(ct)), c.StaffId, staffName, c.HeldOn, c.StartsAt, c.Format, c.VisitType,
            c.Category, codes.FirstOrDefault(), c.VeteranStage, c.DurationMin, c.Status, c.NotesProtected is not null, c.StaffId == me.Id,
            db.Entry(c).Property<uint>("xmin").CurrentValue, codes);
    }

    /// <summary>
    /// Теми картки: від 1 до <see cref="Consultation.MaxTopics"/> різних кодів класифікатора (інакше 400). Неактивна тема — 422
    /// <c>topic_inactive</c>, крім уже збереженої в картці. Повертає коди в порядку запиту без дублів.
    /// </summary>
    private async Task<IReadOnlyList<string>> CheckTopics(IReadOnlyList<string> requested, Consultation c, CancellationToken ct)
    {
        var codes = requested.Select(x => x?.Trim() ?? "").Distinct().ToList();
        if (codes.Count is 0 or > Consultation.MaxTopics || codes.Any(string.IsNullOrEmpty))
            throw new AppException("topics_count", $"Оберіть від 1 до {Consultation.MaxTopics} тем.", StatusCodes.Status400BadRequest);
        var known = await db.Topics.AsNoTracking().Where(t => codes.Contains(t.Code)).ToDictionaryAsync(t => t.Code, t => t.Active, ct);
        if (codes.Any(x => !known.ContainsKey(x))) throw new AppException("topic_unknown", "Невідома тематика.", StatusCodes.Status400BadRequest);
        if (codes.Any(x => !known[x] && c.Topics.All(t => t.TopicCode != x)))
            throw new AppException("topic_inactive", "Тематика більше не використовується.");
        return codes;
    }

    /// <summary>
    /// Теми лежать в окремій таблиці: рядок картки позначається зміненим, щоб діяла перевірка xmin (і росла версія). Коли перша тема та сама,
    /// інтерсептор не бачить зміни полів, тож запис <c>change_log</c> «Topics змінено» (без кодів, як і решта полів psych) додається тут.
    /// </summary>
    private void MarkTopicsChanged(Consultation c, string? firstTopic)
    {
        db.Entry(c).Property(x => x.TopicCode).IsModified = true;
        if (c.TopicCode != firstTopic) return;
        db.AuditEntries.Add(new AuditEntry
        {
            Module = db.Schema, EntityType = nameof(Consultation), EntityId = c.Id, Action = "update",
            Changes = AuditDiff.BuildNames([new FieldChange(nameof(Consultation.Topics), false, true, false)]),
            UserId = db.AuditUser(null), OccurredAt = time.GetUtcNow()
        });
    }

    /// <summary>Теми карток за порядком класифікатора.</summary>
    private async Task<Dictionary<Guid, IReadOnlyList<string>>> TopicsOf(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        if (list.Count == 0) return [];
        var rows = await db.ConsultationTopics.AsNoTracking().Where(t => list.Contains(t.ConsultationId))
            .Join(db.Topics.AsNoTracking(), t => t.TopicCode, x => x.Code, (t, x) => new { t.ConsultationId, t.TopicCode, x.Sort })
            .ToListAsync(ct);
        return rows.GroupBy(r => r.ConsultationId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.OrderBy(r => r.Sort).ThenBy(r => r.TopicCode, StringComparer.Ordinal).Select(r => r.TopicCode).ToList());
    }

    private Task<Dictionary<Guid, Client>> ClientsOf(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return db.Clients.AsNoTracking().Where(c => list.Contains(c.Id)).ToDictionaryAsync(c => c.Id, ct);
    }

    private Task<Dictionary<Guid, string>> StaffNames(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return db.Staff.AsNoTracking().Where(s => list.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.DisplayName, ct);
    }
}
