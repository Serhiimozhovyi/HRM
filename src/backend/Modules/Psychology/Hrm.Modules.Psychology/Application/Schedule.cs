using System.Text.Json;
using Hrm.Modules.Psychology.Domain;
using Hrm.Modules.Psychology.Infrastructure;
using Hrm.Platform.Domain;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Psychology.Application;

public sealed record CreateSlotRequest(Guid? StaffId, DateTimeOffset StartsAt, DateTimeOffset EndsAt, IReadOnlyList<string>? Formats);

public sealed record SlotPatternRequest(
    Guid? StaffId, IReadOnlyList<int> Weekdays, DateOnly From, DateOnly To, IReadOnlyList<string> Times, int? DurationMin, IReadOnlyList<string>? Formats);

public sealed record PatternResult(int Created, int Skipped);

public sealed record ScheduleBookingDto(
    Guid Id, Guid ClientId, string? ClientName, string Format, string Status, bool HasMeetingLink, Guid? ConsultationId, long ClientCode = 0);

public sealed record ScheduleItemDto(Guid SlotId, DateTimeOffset StartsAt, DateTimeOffset EndsAt, IReadOnlyList<string> Formats, string SlotStatus, ScheduleBookingDto? Booking);

public sealed record MeetingLinkRequest(string? Link);

public sealed record MoveBookingRequest(Guid SlotId);

/// <summary>Вільний слот психолога, на який можна перенести запис (той самий формат).</summary>
public sealed record MoveSlotDto(Guid Id, DateTimeOffset StartsAt, DateTimeOffset EndsAt);

/// <summary>Розклад психолога: слоти (разові й тижневий шаблон), день/тиждень із записами, дії над записами.</summary>
public sealed class ScheduleService(
    PsychDbContext db, PsychGate gate, ClientService clients, PsychCrypto crypto, PsychAccessLogger log, PsychSettings settings, TimeProvider time)
{
    public async Task<ScheduleItemDtoList> Schedule(Guid? staffId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        if (to <= from || to - from > TimeSpan.FromDays(62)) throw PsychErrors.Invalid("Період розкладу — до 62 днів.");
        var target = staffId ?? me.Id;
        var onDemand = await clients.NamesOnDemand(ct);
        // З тоглом чужий розклад бачить лише головний психолог (для звичайного — 404, як для неіснуючого).
        if (onDemand && target != me.Id && !me.IsLead) throw PsychErrors.NotFound();
        if (!await db.Staff.AnyAsync(s => s.Id == target && s.Active, ct)) throw PsychErrors.NotFound();

        var slots = await db.Slots.AsNoTracking().Where(s => s.StaffId == target && s.StartsAt >= from && s.StartsAt < to)
            .OrderBy(s => s.StartsAt).ToListAsync(ct);
        var slotIds = slots.Select(s => s.Id).ToList();
        var bookings = await db.Bookings.AsNoTracking()
            .Where(b => slotIds.Contains(b.SlotId) && (b.Status == BookingStatuses.Booked || b.Status == BookingStatuses.Held || b.Status == BookingStatuses.NoShow))
            .ToListAsync(ct);
        // Fail-closed: рядок журналу з усіма показаними записами зберігається (коміт) до розшифрування імен клієнтів; окрема транзакція
        // не потрібна, бо читання нічого не змінює.
        if (bookings.Count > 0)
            await log.Write(me.Kind, AccessActions.List, AccessEntityTypes.Booking, bookings.Select(b => b.Id), ct);
        var clientIds = bookings.Select(b => b.ClientId).Distinct().ToList();
        var clientRows = await db.Clients.AsNoTracking().Where(c => clientIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, ct);
        var consultations = await db.Consultations.AsNoTracking()
            .Where(c => c.BookingId != null && bookings.Select(b => b.Id).Contains(c.BookingId.Value))
            .Select(c => new { c.Id, c.BookingId }).ToListAsync(ct);

        var items = slots.Select(s =>
        {
            var b = bookings.Where(x => x.SlotId == s.Id).OrderBy(x => x.Status == BookingStatuses.Booked ? 0 : 1).FirstOrDefault();
            ScheduleBookingDto? dto = null;
            if (b is not null)
            {
                var view = clients.Describe(clientRows[b.ClientId], onDemand);
                dto = new ScheduleBookingDto(b.Id, b.ClientId, view.FullName, b.Format, b.Status, b.MeetingLinkProtected is not null,
                    consultations.FirstOrDefault(c => c.BookingId == b.Id)?.Id, view.Code);
            }
            return new ScheduleItemDto(s.Id, s.StartsAt, s.EndsAt, s.Formats, s.Status, dto);
        }).ToList();

        return new ScheduleItemDtoList(target, items);
    }

    public async Task<Slot> CreateSlot(CreateSlotRequest request, CancellationToken ct)
    {
        var (me, target) = await Target(request.StaffId, ct);
        var formats = ValidFormats(request.Formats, target);
        var now = time.GetUtcNow();
        var minutes = (request.EndsAt - request.StartsAt).TotalMinutes;
        if (minutes is < 10 or > 240) throw PsychErrors.Invalid("Тривалість слота — від 10 до 240 хвилин.");
        if (request.StartsAt <= now) throw PsychErrors.Invalid("Слот має бути в майбутньому.");
        if (await db.Slots.AnyAsync(s => s.StaffId == target.Id && s.StartsAt < request.EndsAt && s.EndsAt > request.StartsAt, ct))
            throw new AppException("slot_overlap", "Слот перетинається з наявним.", StatusCodes.Status409Conflict);
        var slot = new Slot(target.Id, request.StartsAt, request.EndsAt, formats);
        db.Slots.Add(slot);
        log.Add(me.Kind, AccessActions.Create, AccessEntityTypes.Slot, [slot.Id]);
        await db.SaveChangesAsync(ct);
        return slot;
    }

    public async Task<PatternResult> CreatePattern(SlotPatternRequest request, CancellationToken ct)
    {
        var (me, target) = await Target(request.StaffId, ct);
        var formats = ValidFormats(request.Formats, target);
        var duration = request.DurationMin ?? await settings.DefaultSlotMinutes(ct);
        var now = time.GetUtcNow();
        var planned = BookingRules.ExpandPattern(request.Weekdays, request.From, request.To, request.Times, duration, now);
        if (planned.Count == 0) return new PatternResult(0, 0);

        var min = planned[0].Start;
        var max = planned[^1].End;
        var existing = await db.Slots.AsNoTracking().Where(s => s.StaffId == target.Id && s.StartsAt < max && s.EndsAt > min)
            .Select(s => new { s.StartsAt, s.EndsAt }).ToListAsync(ct);
        var created = new List<Slot>();
        foreach (var (start, end) in planned)
        {
            if (existing.Any(e => e.StartsAt < end && e.EndsAt > start) || created.Any(c => c.StartsAt < end && c.EndsAt > start)) continue;
            created.Add(new Slot(target.Id, start, end, formats));
        }
        db.Slots.AddRange(created);
        if (created.Count > 0) log.Add(me.Kind, AccessActions.Create, AccessEntityTypes.Slot, created.Select(s => s.Id));
        await db.SaveChangesAsync(ct);
        return new PatternResult(created.Count, planned.Count - created.Count);
    }

    public async Task DeleteSlot(Guid slotId, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var slot = await db.Slots.FirstOrDefaultAsync(s => s.Id == slotId, ct) ?? throw PsychErrors.NotFound();
        if (slot.StaffId != me.Id && !me.IsLead) throw PsychErrors.NotFound();
        if (await db.Bookings.AnyAsync(b => b.SlotId == slot.Id && b.Status == BookingStatuses.Booked, ct))
            throw new AppException("slot_booked", "На цей слот є запис: спершу скасуйте його.", StatusCodes.Status409Conflict);
        // Слот з історією (скасовані, проведені записи) не видаляється фізично: блокується й зникає з вибору.
        if (await db.Bookings.AnyAsync(b => b.SlotId == slot.Id, ct)) slot.Block();
        else db.Slots.Remove(slot);
        log.Add(me.Kind, AccessActions.Update, AccessEntityTypes.Slot, [slot.Id]);
        await db.SaveChangesAsync(ct);
    }

    public async Task CancelByStaff(Guid bookingId, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var booking = await Load(bookingId, me, ct);
        booking.Cancel("staff", time.GetUtcNow());
        log.Add(me.Kind, AccessActions.Cancel, AccessEntityTypes.Booking, [booking.Id]);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Вільні слоти психолога цього запису з форматом запису, від найближчого. Без даних клієнтів, тож без рядка журналу.</summary>
    public async Task<IReadOnlyList<MoveSlotDto>> MoveSlots(Guid bookingId, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var booking = await Load(bookingId, me, ct);
        var now = time.GetUtcNow();
        var slots = await db.Slots.AsNoTracking()
            .Where(s => s.StaffId == booking.StaffId && s.Status == SlotStatuses.Open && s.StartsAt > now && s.Formats.Contains(booking.Format))
            .Where(s => !db.Bookings.Any(b => b.SlotId == s.Id && b.Status == BookingStatuses.Booked))
            .OrderBy(s => s.StartsAt).Take(200).ToListAsync(ct);
        return slots.Select(s => new MoveSlotDto(s.Id, s.StartsAt, s.EndsAt)).ToList();
    }

    /// <summary>
    /// Перенесення запису психологом на інший власний вільний слот: старий запис знято, новий створено однією транзакцією; формат, опис
    /// запиту й посилання переходять. Обмежень самозапису (мінімальний час, горизонт) немає: про новий час психолог домовляється сам.
    /// </summary>
    public async Task<Guid> Move(Guid bookingId, MoveBookingRequest request, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var old = await Load(bookingId, me, ct);
        var now = time.GetUtcNow();
        if (request.SlotId == old.SlotId) throw new AppException("same_slot", "Оберіть інший час.");
        var slot = await db.Slots.AsNoTracking().FirstOrDefaultAsync(s => s.Id == request.SlotId && s.StaffId == old.StaffId && s.Status == SlotStatuses.Open, ct)
            ?? throw PsychErrors.NotFound();
        if (slot.StartsAt <= now) throw new AppException("slot_in_past", "Цей час уже минув. Оберіть інший.");
        if (!slot.Formats.Contains(old.Format)) throw new AppException("format_not_offered", "Цей формат у вибраний час не пропонується.");
        if (await db.Bookings.AnyAsync(b => b.SlotId == slot.Id && b.Status == BookingStatuses.Booked, ct)) throw SlotTaken();

        old.MoveAway(now);
        var id = Guid.CreateVersion7();
        var moved = Booking.Create(slot, old.ClientId, old.Format, old.Id, id, old.StaffId == me.Id ? "staff" : "lead");
        moved.SetRequest(crypto.ProtectOrNull("booking", id, "request", crypto.UnprotectOrNull("booking", old.Id, "request", old.RequestProtected)));
        moved.SetMeetingLink(crypto.ProtectOrNull("booking", id, "meeting_link", crypto.UnprotectOrNull("booking", old.Id, "meeting_link", old.MeetingLinkProtected)));
        db.Bookings.Add(moved);
        log.Add(me.Kind, AccessActions.Update, AccessEntityTypes.Booking, [old.Id, id]);
        try { await db.SaveChangesAsync(ct); }
        catch (Exception ex) when (PsychErrors.IsUnique(ex, PsychDbContext.BookingSlotIndex)) { throw SlotTaken(); }
        return id;
    }

    private static AppException SlotTaken() => new("slot_taken", "Цей час уже зайнято. Оберіть інший.", StatusCodes.Status409Conflict);

    public async Task NoShow(Guid bookingId, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var booking = await Load(bookingId, me, ct);
        if (booking.StartsAt > time.GetUtcNow()) throw new AppException("too_early", "Запис ще не розпочався.");
        booking.MarkNoShow();
        log.Add(me.Kind, AccessActions.Update, AccessEntityTypes.Booking, [booking.Id]);
        await db.SaveChangesAsync(ct);
    }

    public async Task SetMeetingLink(Guid bookingId, MeetingLinkRequest request, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var booking = await Load(bookingId, me, ct);
        var link = request.Link?.Trim();
        if (!string.IsNullOrEmpty(link)
            && (link.Length > 500 || !Uri.TryCreate(link, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps))
            throw PsychErrors.Invalid("Посилання на зустріч — https-адреса до 500 символів.");
        booking.SetMeetingLink(crypto.ProtectOrNull("booking", booking.Id, "meeting_link", link));
        log.Add(me.Kind, AccessActions.Update, AccessEntityTypes.Booking, [booking.Id]);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Дії над записом: власник слота або головний психолог; для решти — 404 (безпечніший з двох читань ТДР, див. «Відхилення»).</summary>
    private async Task<Booking> Load(Guid bookingId, Staff me, CancellationToken ct)
    {
        var booking = await db.Bookings.FirstOrDefaultAsync(b => b.Id == bookingId, ct) ?? throw PsychErrors.NotFound();
        return booking.StaffId == me.Id || me.IsLead ? booking : throw PsychErrors.NotFound();
    }

    private async Task<(Staff Me, Staff Target)> Target(Guid? staffId, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        if (staffId is null || staffId == me.Id) return (me, me);
        if (!me.IsLead) throw PsychErrors.NotFound();
        var target = await db.Staff.AsNoTracking().FirstOrDefaultAsync(s => s.Id == staffId && s.Active, ct) ?? throw PsychErrors.NotFound();
        return (me, target);
    }

    private static List<string> ValidFormats(IReadOnlyList<string>? requested, Staff target)
    {
        var formats = (requested is { Count: > 0 } ? requested : target.Formats).Distinct().ToList();
        if (formats.Any(f => !Formats.IsValid(f) || !target.Formats.Contains(f)))
            throw PsychErrors.Invalid("Формат не пропонується цим психологом.");
        return formats;
    }
}

public sealed record ScheduleItemDtoList(Guid StaffId, IReadOnlyList<ScheduleItemDto> Items);
