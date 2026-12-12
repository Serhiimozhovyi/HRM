using Hrm.Platform.Messaging;

namespace Hrm.Modules.Psychology.Domain;

// Події Psychology живуть тут, а не в Contracts: лише psych.outbox_message, лише власний реєстр диспетчера Psychology
// (ILocalIntegrationEvent). Payload — id і вид, без імен, дат і змісту.

[IntegrationEvent("psych.booking-created")]
public sealed record BookingCreated(Guid BookingId) : ILocalIntegrationEvent;

/// <param name="By"><c>client</c> або <c>staff</c>.</param>
[IntegrationEvent("psych.booking-cancelled")]
public sealed record BookingCancelled(Guid BookingId, string By) : ILocalIntegrationEvent;

[IntegrationEvent("psych.booking-rescheduled")]
public sealed record BookingRescheduled(Guid BookingId, Guid FromBookingId) : ILocalIntegrationEvent;

/// <param name="Kind"><c>day</c> або <c>2h</c>.</param>
[IntegrationEvent("psych.reminder-due")]
public sealed record ReminderDue(Guid BookingId, string Kind) : ILocalIntegrationEvent;

// Групові заняття (зріз 3, ADR-0026). Тип події реєструється в PR, що її вперше піднімає; обробники — PR 4 (до того подія відомого
// типу без обробників позначається доставленою). Payload — лише id, вид і час, без назви, виду заходу й учасників.

[IntegrationEvent("psych.group-registered")]
public sealed record GroupRegistered(Guid RegistrationId) : ILocalIntegrationEvent;

/// <param name="By"><c>client</c>, <c>staff</c> або <c>session</c>.</param>
[IntegrationEvent("psych.group-registration-cancelled")]
public sealed record GroupRegistrationCancelled(Guid RegistrationId, string By) : ILocalIntegrationEvent;

[IntegrationEvent("psych.group-session-cancelled")]
public sealed record GroupSessionCancelled(Guid SessionId) : ILocalIntegrationEvent;

/// <param name="StartsAt">Новий початок: ключ дедуплікації повідомлення залежить від нього, тож друге перенесення не губиться.</param>
[IntegrationEvent("psych.group-session-rescheduled")]
public sealed record GroupSessionRescheduled(Guid SessionId, DateTimeOffset StartsAt) : ILocalIntegrationEvent;
