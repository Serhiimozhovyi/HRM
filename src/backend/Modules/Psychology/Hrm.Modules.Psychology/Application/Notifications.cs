using Hrm.Modules.Notifications.Contracts;
using Hrm.Modules.Psychology.Domain;
using Hrm.Modules.Psychology.Infrastructure;
using Hrm.Platform.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Psychology.Application;

/// <summary>
/// Сповіщення без змісту: лише дата, час і формат (<see cref="CareTemplateCodes.AllowedModelKeys"/>). Одержувач клієнта — користувач із
/// розшифрованої особи клієнта; клієнт без облікового запису (внесений вручну) сповіщень не отримує. Дедуплікація
/// за (користувач, непрозорий ключ <see cref="PsychCrypto.NotifyKey"/>) на боці Notifications: id запису в <c>notify</c> не
/// потрапляє; inbox обробника лишається в PsychDbContext. Підтвердження, перенесення й нагадування надсилаються лише для запису,
/// що досі <c>booked</c> (скасований до доставки події не отримує «підтверджено»/«нагадування»); повідомлення про скасування — завжди.
/// </summary>
public sealed class PsychNotifier(PsychDbContext db, ClientService clients, PsychCrypto crypto, IUserNotifications notifications)
{
    public const string ClientRecipient = "client";
    public const string StaffRecipient = "staff";

    public async Task ToClient(Guid bookingId, string template, string kind, CancellationToken ct, bool onlyIfBooked = true)
    {
        var booking = await db.Bookings.AsNoTracking().FirstOrDefaultAsync(b => b.Id == bookingId, ct);
        if (booking is null || (onlyIfBooked && booking.Status != BookingStatuses.Booked)) return;
        var client = await db.Clients.AsNoTracking().FirstOrDefaultAsync(c => c.Id == booking.ClientId, ct);
        if (client is null) return;
        if (clients.Identity(client).UserId is not { } userId) return;
        await notifications.Send([userId], template, Model(booking), crypto.NotifyKey(bookingId, kind, ClientRecipient), ct);
    }

    public async Task ToStaff(Guid bookingId, string template, string kind, CancellationToken ct, bool onlyIfBooked = true)
    {
        var booking = await db.Bookings.AsNoTracking().FirstOrDefaultAsync(b => b.Id == bookingId, ct);
        if (booking is null || (onlyIfBooked && booking.Status != BookingStatuses.Booked)) return;
        var staff = await db.Staff.AsNoTracking().FirstOrDefaultAsync(s => s.Id == booking.StaffId && s.Active, ct);
        if (staff is null) return;
        await notifications.Send([staff.UserId], template, Model(booking), crypto.NotifyKey(bookingId, kind, StaffRecipient), ct);
    }

    /// <summary>
    /// Підтвердження реєстрації на захід — той самий шаблон, що й для консультації (<see cref="CareTemplateCodes.BookingConfirmed"/>):
    /// лише дата, час і формат, без виду, назви й теми заходу. Лише для учасника, що досі зареєстрований.
    /// </summary>
    public async Task ToGroupClient(Guid participantId, string template, string kind, CancellationToken ct)
    {
        var participant = await db.GroupParticipants.AsNoTracking().FirstOrDefaultAsync(p => p.Id == participantId, ct);
        if (participant is null || participant.Status != GroupParticipantStatuses.Registered) return;
        var e = await db.GroupEvents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == participant.EventId, ct);
        if (e is null || !e.IsOpen) return;
        var client = await db.Clients.AsNoTracking().FirstOrDefaultAsync(c => c.Id == participant.ClientId, ct);
        if (client is null || clients.Identity(client).UserId is not { } userId) return;
        var model = new Dictionary<string, string>
        {
            ["date"] = BookingRules.KyivDateText(e.StartsAt),
            ["time"] = BookingRules.KyivTimeText(e.StartsAt),
            ["format"] = Formats.Label(e.Format)
        };
        await notifications.Send([userId], template, model, crypto.NotifyKey(participantId, kind, ClientRecipient), ct);
    }

    private static Dictionary<string, string> Model(Booking booking) => new()
    {
        ["date"] = BookingRules.KyivDateText(booking.StartsAt),
        ["time"] = BookingRules.KyivTimeText(booking.StartsAt),
        ["format"] = Formats.Label(booking.Format)
    };
}

internal sealed class BookingCreatedHandler(PsychDbContext db, PsychNotifier notifier) : IIntegrationEventHandler<BookingCreated>
{
    public async Task Handle(BookingCreated evt, CancellationToken ct)
    {
        await notifier.ToClient(evt.BookingId, CareTemplateCodes.BookingConfirmed, "created", ct);
        await notifier.ToStaff(evt.BookingId, CareTemplateCodes.StaffNewBooking, "created", ct);
        await db.SaveChangesAsync(ct);
    }
}

internal sealed class BookingCancelledHandler(PsychDbContext db, PsychNotifier notifier) : IIntegrationEventHandler<BookingCancelled>
{
    public async Task Handle(BookingCancelled evt, CancellationToken ct)
    {
        if (evt.By == "client") await notifier.ToStaff(evt.BookingId, CareTemplateCodes.StaffBookingCancelled, "cancelled", ct, onlyIfBooked: false);
        else await notifier.ToClient(evt.BookingId, CareTemplateCodes.BookingCancelled, "cancelled", ct, onlyIfBooked: false);
        await db.SaveChangesAsync(ct);
    }
}

internal sealed class BookingRescheduledHandler(PsychDbContext db, PsychNotifier notifier) : IIntegrationEventHandler<BookingRescheduled>
{
    public async Task Handle(BookingRescheduled evt, CancellationToken ct)
    {
        await notifier.ToClient(evt.BookingId, CareTemplateCodes.BookingRescheduled, "created", ct);
        await notifier.ToStaff(evt.BookingId, CareTemplateCodes.StaffNewBooking, "created", ct);
        await db.SaveChangesAsync(ct);
    }
}

internal sealed class ReminderDueHandler(PsychDbContext db, PsychNotifier notifier) : IIntegrationEventHandler<ReminderDue>
{
    public async Task Handle(ReminderDue evt, CancellationToken ct)
    {
        await notifier.ToClient(evt.BookingId, CareTemplateCodes.Reminder, $"reminder-{evt.Kind}", ct);
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>
/// Вікно опитування відкрито: запрошення учасникам «був» (з облікового запису клієнта) — нейтральний текст лише з датою заходу.
/// Адресати — зі статусу <c>attended</c>, не з токенів; ключ дедуплікації — HMAC від id заходу, без одержувача.
/// </summary>
internal sealed class GroupFeedbackOpenedHandler(PsychDbContext db, ClientService clients, PsychCrypto crypto, IUserNotifications notifications)
    : IIntegrationEventHandler<GroupFeedbackOpened>
{
    public async Task Handle(GroupFeedbackOpened evt, CancellationToken ct)
    {
        var e = await db.GroupEvents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == evt.EventId, ct);
        if (e is null || e.Status != GroupStatuses.Held) return;
        var clientIds = await db.GroupParticipants.AsNoTracking()
            .Where(p => p.EventId == e.Id && p.Status == GroupParticipantStatuses.Attended).Select(p => p.ClientId).ToListAsync(ct);
        var rows = await db.Clients.AsNoTracking().Where(c => clientIds.Contains(c.Id)).ToListAsync(ct);
        var users = rows.Select(c => clients.Identity(c).UserId).OfType<Guid>().Distinct().ToList();
        if (users.Count > 0)
            await notifications.Send(users, CareTemplateCodes.GroupFeedback,
                new Dictionary<string, string> { ["date"] = BookingRules.KyivDateText(e.StartsAt) },
                crypto.NotifyKey(e.Id, "group-feedback", PsychNotifier.ClientRecipient), ct);
        await db.SaveChangesAsync(ct);
    }
}

internal sealed class GroupRegisteredHandler(PsychDbContext db, PsychNotifier notifier) : IIntegrationEventHandler<GroupRegistered>
{
    public async Task Handle(GroupRegistered evt, CancellationToken ct)
    {
        await notifier.ToGroupClient(evt.ParticipantId, CareTemplateCodes.BookingConfirmed, $"group-registered-{evt.Nonce:N}", ct);
        await db.SaveChangesAsync(ct);
    }
}
