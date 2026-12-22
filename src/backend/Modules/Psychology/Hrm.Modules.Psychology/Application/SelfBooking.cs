using Hrm.Modules.Psychology.Domain;
using Hrm.Modules.Psychology.Infrastructure;
using Hrm.Platform.Calendar;
using Hrm.Platform.Domain;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Psychology.Application;

public sealed record ConsentDto(int Version, string Text);

public sealed record PublicStaffDto(Guid Id, string Name, IReadOnlyList<string> Formats, string? About, string? OfficeLocation);

public sealed record FreeSlotDto(Guid Id, Guid StaffId, string StaffName, DateTimeOffset StartsAt, DateTimeOffset EndsAt, IReadOnlyList<string> Formats);

public sealed record CreateBookingRequest(Guid SlotId, string Format, string? Request, int ConsentVersion);

public sealed record RescheduleRequest(Guid SlotId);

public sealed record MyBookingDto(
    Guid Id, DateTimeOffset StartsAt, string Format, string Status, Guid StaffId, string StaffName, string? StaffOffice,
    string? MeetingLink, string? Request, bool CanChange, Guid? RescheduledFromId);

/// <summary>Самозапис працівника в кабінеті: лише власні записи (клієнт — за HMAC від UserId), без доступу до карток.</summary>
public sealed class SelfBookingService(
    PsychDbContext db, ClientService clients, PsychCrypto crypto, PsychSettings settings, PsychAccessLogger log,
    ICurrentUser user, TimeProvider time)
{
    public const int MaxRequestLength = 2000;

    /// <summary>Текст згоди (БВ-9): формулювання підтвердити з юристом (TDD, питання 2); версія — Settings <c>psych.consent-version</c>.</summary>
    public const string ConsentText =
        "Я погоджуюсь на обробку моїх персональних даних для запису й проведення консультацій служби підтримки. " +
        "Мої дані бачать лише спеціалісти служби; керівник і HR не бачать факту запису. " +
        "Дані зберігаються 3 роки від дати консультації, після чого видаляються.";

    public async Task<ConsentDto> Consent(CancellationToken ct) => new(await settings.ConsentVersion(ct), ConsentText);

    public async Task<IReadOnlyList<PublicStaffDto>> Staff(CancellationToken ct) =>
        (await db.Staff.AsNoTracking().Where(s => s.Active).OrderBy(s => s.DisplayName).ToListAsync(ct))
            .Select(s => new PublicStaffDto(s.Id, s.DisplayName, s.Formats, s.About, s.OfficeLocation)).ToList();

    public async Task<IReadOnlyList<FreeSlotDto>> FreeSlots(Guid? staffId, string? format, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct)
    {
        if (format is not null && !Formats.IsValid(format)) throw PsychErrors.Invalid("Невідомий формат.");
        var limits = await settings.Booking(ct);
        var now = time.GetUtcNow();
        var earliest = now.AddHours(limits.MinLeadHours);
        var latest = now.AddDays(limits.HorizonDays);
        if (from is { } f && f > earliest) earliest = f;
        if (to is { } t && t < latest) latest = t;

        var query = db.Slots.AsNoTracking()
            .Where(s => s.Status == SlotStatuses.Open && s.StartsAt >= earliest && s.StartsAt <= latest)
            .Where(s => !db.Bookings.Any(b => b.SlotId == s.Id && b.Status == BookingStatuses.Booked))
            .Join(db.Staff.Where(x => x.Active), s => s.StaffId, x => x.Id, (s, x) => new { Slot = s, Staff = x });
        if (staffId is { } id) query = query.Where(r => r.Slot.StaffId == id);
        var rows = await query.OrderBy(r => r.Slot.StartsAt).Take(500).ToListAsync(ct);
        return rows
            .Select(r => new FreeSlotDto(r.Slot.Id, r.Staff.Id, r.Staff.DisplayName, r.Slot.StartsAt, r.Slot.EndsAt,
                r.Slot.Formats.Intersect(r.Staff.Formats).ToList()))
            .Where(s => s.Formats.Count > 0 && (format is null || s.Formats.Contains(format)))
            .ToList();
    }

    public async Task<IReadOnlyList<MyBookingDto>> My(CancellationToken ct)
    {
        var client = await ClientOfCaller(ct);
        if (client is null) return [];
        var limits = await settings.Booking(ct);
        var now = time.GetUtcNow();
        var since = now.AddDays(-60);
        var rows = await db.Bookings.AsNoTracking()
            .Where(b => b.ClientId == client.Id && b.StartsAt >= since)
            .Join(db.Staff, b => b.StaffId, s => s.Id, (b, s) => new { Booking = b, Staff = s })
            .OrderBy(r => r.Booking.StartsAt).ToListAsync(ct);
        return rows.Select(r => ToDto(r.Booking, r.Staff, now, limits)).ToList();
    }

    public async Task<MyBookingDto> Create(CreateBookingRequest request, CancellationToken ct)
    {
        var userId = user.UserId ?? throw new ForbiddenException();
        var consent = await settings.ConsentVersion(ct);
        if (request.ConsentVersion != consent)
            throw new AppException("consent_required", "Потрібна згода на обробку даних актуальної версії.");
        ValidateRequestText(request.Request);

        var client = await clients.EnsureForUser(userId, user.EmployeeId, consent, ct);
        var limits = await settings.Booking(ct);
        var now = time.GetUtcNow();
        var (slot, staff) = await LoadSlot(request.SlotId, ct);
        BookingRules.EnsureBookable(slot.StartsAt, now, limits);
        BookingRules.EnsureFormat(slot.Formats, staff.Formats, request.Format);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockClient(client.Id, ct);
        await EnsureNotTaken(slot.Id, ct);
        BookingRules.EnsureActiveLimit(await ActiveCount(client.Id, null, now, ct), limits.MaxActive);

        var booking = NewBooking(slot, client, request.Format, request.Request, null);
        log.Add(PsychAccessLogger.ClientKind, AccessActions.Create, AccessEntityTypes.Booking, [booking.Id]);
        await SaveBooking(ct);
        await tx.CommitAsync(ct);
        return ToDto(booking, staff, now, limits);
    }

    public async Task<MyBookingDto> Reschedule(Guid bookingId, RescheduleRequest request, CancellationToken ct)
    {
        var client = await ClientOfCaller(ct) ?? throw PsychErrors.NotFound();
        var limits = await settings.Booking(ct);
        var now = time.GetUtcNow();
        var old = await db.Bookings.FirstOrDefaultAsync(b => b.Id == bookingId && b.ClientId == client.Id, ct) ?? throw PsychErrors.NotFound();
        if (!old.IsActive) throw new AppException("booking_not_active", "Запис уже не активний.", StatusCodes.Status409Conflict);
        BookingRules.EnsureCanChange(old.StartsAt, now, limits.CancelMinHours);
        if (request.SlotId == old.SlotId) throw new AppException("same_slot", "Оберіть інший час.");

        var (slot, staff) = await LoadSlot(request.SlotId, ct);
        BookingRules.EnsureBookable(slot.StartsAt, now, limits);
        BookingRules.EnsureFormat(slot.Formats, staff.Formats, old.Format);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockClient(client.Id, ct);
        await EnsureNotTaken(slot.Id, ct);
        BookingRules.EnsureActiveLimit(await ActiveCount(client.Id, old.Id, now, ct), limits.MaxActive);

        // Одна транзакція: старий запис скасовано, новий створено; формат і опис запиту переходять до нового запису.
        var requestText = crypto.UnprotectOrNull("booking", old.Id, "request", old.RequestProtected);
        old.Cancel("client", now);
        var booking = NewBooking(slot, client, old.Format, requestText, old.Id);
        log.Add(PsychAccessLogger.ClientKind, AccessActions.Update, AccessEntityTypes.Booking, [old.Id, booking.Id]);
        await SaveBooking(ct);
        await tx.CommitAsync(ct);
        return ToDto(booking, staff, now, limits);
    }

    public async Task Cancel(Guid bookingId, CancellationToken ct)
    {
        var client = await ClientOfCaller(ct) ?? throw PsychErrors.NotFound();
        var limits = await settings.Booking(ct);
        var now = time.GetUtcNow();
        var booking = await db.Bookings.FirstOrDefaultAsync(b => b.Id == bookingId && b.ClientId == client.Id, ct) ?? throw PsychErrors.NotFound();
        if (!booking.IsActive) throw new AppException("booking_not_active", "Запис уже не активний.", StatusCodes.Status409Conflict);
        BookingRules.EnsureCanChange(booking.StartsAt, now, limits.CancelMinHours);
        booking.Cancel("client", now);
        log.Add(PsychAccessLogger.ClientKind, AccessActions.Cancel, AccessEntityTypes.Booking, [booking.Id]);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Файл календаря власного чинного запису. Назва нейтральна, без психолога, місця й посилання: календарями часто діляться.
    /// UID — HMAC першого запису ланцюжка перенесень: після перенесення той самий файл оновлює подію, а id запису не виходить з <c>psych</c>.
    /// </summary>
    public async Task<string> Calendar(Guid bookingId, CancellationToken ct)
    {
        var client = await ClientOfCaller(ct) ?? throw PsychErrors.NotFound();
        var booking = await db.Bookings.AsNoTracking().FirstOrDefaultAsync(b => b.Id == bookingId && b.ClientId == client.Id, ct) ?? throw PsychErrors.NotFound();
        if (!booking.IsActive) throw new AppException("booking_not_active", "Запис уже не активний.", StatusCodes.Status409Conflict);
        var endsAt = await db.Slots.AsNoTracking().Where(s => s.Id == booking.SlotId).Select(s => s.EndsAt).FirstAsync(ct);
        var (root, from) = (booking.Id, booking.RescheduledFromId);
        for (var i = 0; i < 50 && from is { } previous; i++)
        {
            root = previous;
            from = await db.Bookings.AsNoTracking().Where(b => b.Id == previous && b.ClientId == client.Id).Select(b => b.RescheduledFromId).FirstOrDefaultAsync(ct);
        }
        await log.Write(PsychAccessLogger.ClientKind, AccessActions.Export, AccessEntityTypes.Booking, [booking.Id], ct);
        return CareCalendar.Build(crypto, root, booking.StartsAt, endsAt, time.GetUtcNow());
    }

    private Booking NewBooking(Slot slot, Client client, string format, string? request, Guid? from)
    {
        var id = Guid.CreateVersion7();
        var booking = Booking.Create(slot, client.Id, format, from, id);
        booking.SetRequest(crypto.ProtectOrNull("booking", id, "request", request?.Trim()));
        client.Touch(time.GetUtcNow());
        db.Bookings.Add(booking);
        return booking;
    }

    private async Task SaveBooking(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (Exception ex) when (PsychErrors.IsUnique(ex, PsychDbContext.BookingSlotIndex))
        {
            throw new AppException("slot_taken", "Цей час уже зайнято. Оберіть інший.", StatusCodes.Status409Conflict);
        }
    }

    private async Task<(Slot Slot, Staff Staff)> LoadSlot(Guid slotId, CancellationToken ct)
    {
        var slot = await db.Slots.AsNoTracking().FirstOrDefaultAsync(s => s.Id == slotId && s.Status == SlotStatuses.Open, ct)
            ?? throw PsychErrors.NotFound();
        var staff = await db.Staff.AsNoTracking().FirstOrDefaultAsync(s => s.Id == slot.StaffId && s.Active, ct) ?? throw PsychErrors.NotFound();
        return (slot, staff);
    }

    private async Task EnsureNotTaken(Guid slotId, CancellationToken ct)
    {
        if (await db.Bookings.AnyAsync(b => b.SlotId == slotId && b.Status == BookingStatuses.Booked, ct))
            throw new AppException("slot_taken", "Цей час уже зайнято. Оберіть інший.", StatusCodes.Status409Conflict);
    }

    private Task<int> ActiveCount(Guid clientId, Guid? except, DateTimeOffset now, CancellationToken ct) =>
        db.Bookings.CountAsync(b => b.ClientId == clientId && b.Status == BookingStatuses.Booked && b.StartsAt > now && b.Id != except, ct);

    /// <summary>Серіалізує записи одного клієнта (ліміт активних записів не обходиться паралельними запитами).</summary>
    private Task<int> LockClient(Guid clientId, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtextextended({clientId.ToString()}, 0))", ct);

    private async Task<Client?> ClientOfCaller(CancellationToken ct) =>
        user.UserId is { } id ? await clients.FindByUser(id, ct) : null;

    private static void ValidateRequestText(string? text)
    {
        if (text is { Length: > MaxRequestLength }) throw PsychErrors.Invalid($"Опис запиту — до {MaxRequestLength} символів.");
    }

    private MyBookingDto ToDto(Booking b, Staff staff, DateTimeOffset now, BookingLimits limits)
    {
        var link = b.Status == BookingStatuses.Booked && b.Format == Formats.Online
            ? crypto.UnprotectOrNull("booking", b.Id, "meeting_link", b.MeetingLinkProtected) : null;
        return new MyBookingDto(b.Id, b.StartsAt, b.Format, b.Status, staff.Id, staff.DisplayName, staff.OfficeLocation, link,
            crypto.UnprotectOrNull("booking", b.Id, "request", b.RequestProtected),
            b.IsActive && b.StartsAt - now >= TimeSpan.FromHours(limits.CancelMinHours), b.RescheduledFromId);
    }
}

/// <summary>Нейтральна подія календаря для запису чи заходу: лише час, без слів про психологію, назви, місця й посилання; позначена приватною.</summary>
public static class CareCalendar
{
    public const string Title = "Зустріч";
    public const string Details = "Подробиці у вашому кабінеті HRM.";
    public const string FileName = "zustrich.ics";

    public static string Build(PsychCrypto crypto, Guid id, DateTimeOffset startsAt, DateTimeOffset endsAt, DateTimeOffset now) =>
        CalendarFile.Build(new CalendarEntry(crypto.NotifyKey(id, "calendar", PsychNotifier.ClientRecipient)["care:".Length..], startsAt, endsAt,
            Title, Details, Private: true), "Calendar", now);
}
