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

/// <summary>Вікно опитування заходу відкрито: адресатів (статус <c>attended</c>) обробник бере сам, без зв'язку з токенами.</summary>
[IntegrationEvent("psych.group-feedback-open")]
public sealed record GroupFeedbackOpened(Guid EventId) : ILocalIntegrationEvent;

/// <summary>Самозапис на груповий захід (TDD «Психологія, зріз 3», PR 3): підтвердження працівникові без змісту заходу.</summary>
/// <param name="Nonce">Новий для кожної реєстрації: повторна реєстрація того самого учасника отримує своє підтвердження.</param>
[IntegrationEvent("psych.group-registered")]
public sealed record GroupRegistered(Guid ParticipantId, Guid Nonce) : ILocalIntegrationEvent;
