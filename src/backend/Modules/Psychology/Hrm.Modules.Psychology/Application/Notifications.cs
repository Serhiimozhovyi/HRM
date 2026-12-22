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
    /// Ранкове нагадування психологу про консультації дня: дата, кількість і час першої, без клієнтів і тем. Один раз на день (ключ — HMAC психолога
    /// й дати).
    /// </summary>
    public Task<int> StaffDay(Guid staffId, Guid userId, DateOnly day, int count, DateTimeOffset first, CancellationToken ct) =>
        notifications.Send([userId], CareTemplateCodes.StaffDay, new Dictionary<string, string>
        {
            ["date"] = day.ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture),
            ["count"] = count.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["time"] = BookingRules.KyivTimeText(first)
        }, crypto.NotifyKey(staffId, $"staff-day-{day:yyyy-MM-dd}", StaffRecipient), ct);

    /// <summary>
    /// Підтвердження реєстрації на захід — той самий шаблон, що й для консультації (<see cref="CareTemplateCodes.BookingConfirmed"/>):
    /// лише дата, час і формат, без виду, назви й теми заходу. Лише для учасника, що досі зареєстрований.
    /// </summary>
    public async Task ToGroupClient(Guid participantId, string template, string kind, CancellationToken ct,
        string? onlyStatus = GroupParticipantStatuses.Registered, bool onlyIfOpen = true)
    {
        var participant = await db.GroupParticipants.AsNoTracking().FirstOrDefaultAsync(p => p.Id == participantId, ct);
        if (participant is null || (onlyStatus is not null && participant.Status != onlyStatus)) return;
        var e = await db.GroupEvents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == participant.EventId, ct);
        if (e is null || (onlyIfOpen && !e.IsOpen)) return;
        var client = await db.Clients.AsNoTracking().FirstOrDefaultAsync(c => c.Id == participant.ClientId, ct);
        if (client is null || clients.Identity(client).UserId is not { } userId) return;
        var model = new Dictionary<string, string>
        {
            ["date"] = BookingRules.KyivDateText(e.StartsAt),
            ["time"] = BookingRules.KyivTimeText(e.StartsAt),
            ["format"] = Formats.Label(e.Format)
        };
        if (template == CareTemplateCodes.SeatOffered && participant.OfferExpiresAt is { } until)
            model["until"] = $"{BookingRules.KyivDateText(until)} {BookingRules.KyivTimeText(until)}";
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
        // Психолог, що сам переніс запис, повідомлення не потребує; за колегу (головний) — колезі обидва: старий час і новий.
        if (evt.By == "lead")
            await notifier.ToStaff(evt.FromBookingId, CareTemplateCodes.StaffBookingCancelled, "cancelled", ct, onlyIfBooked: false);
        if (evt.By != "staff") await notifier.ToStaff(evt.BookingId, CareTemplateCodes.StaffNewBooking, "created", ct);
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

/// <summary>Пропозиція місця з листа очікування (PR 4): лише якщо учасник досі <c>offered</c>; ключ — з nonce пропозиції.</summary>
internal sealed class GroupOfferedHandler(PsychDbContext db, PsychNotifier notifier) : IIntegrationEventHandler<GroupOffered>
{
    public async Task Handle(GroupOffered evt, CancellationToken ct)
    {
        await notifier.ToGroupClient(evt.ParticipantId, CareTemplateCodes.SeatOffered, $"group-offered-{evt.Nonce:N}", ct, GroupParticipantStatuses.Offered);
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Скасування заходу психологом (PR 4): повідомлення про скасування запису — завжди, як і для консультацій.</summary>
internal sealed class GroupCancelledHandler(PsychDbContext db, PsychNotifier notifier) : IIntegrationEventHandler<GroupCancelled>
{
    public async Task Handle(GroupCancelled evt, CancellationToken ct)
    {
        await notifier.ToGroupClient(evt.ParticipantId, CareTemplateCodes.BookingCancelled, $"group-cancelled-{evt.By}", ct, onlyStatus: null, onlyIfOpen: false);
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Нагадування учасникові заходу (PR 4): той самий шаблон, що й для консультації; лише зареєстрованому на відкритий захід.</summary>
internal sealed class GroupReminderDueHandler(PsychDbContext db, PsychNotifier notifier) : IIntegrationEventHandler<GroupReminderDue>
{
    public async Task Handle(GroupReminderDue evt, CancellationToken ct)
    {
        await notifier.ToGroupClient(evt.ParticipantId, CareTemplateCodes.Reminder, $"group-reminder-{evt.Kind}", ct);
        await db.SaveChangesAsync(ct);
    }
}
