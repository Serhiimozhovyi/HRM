using Hrm.Platform.Messaging;

namespace Hrm.Modules.Psychology.Domain;

// Події Psychology живуть тут, а не в Contracts: лише psych.outbox_message, лише власний реєстр диспетчера Psychology
// (ILocalIntegrationEvent). Payload — id і вид, без імен, дат і змісту.

[IntegrationEvent("psych.booking-created")]
public sealed record BookingCreated(Guid BookingId) : ILocalIntegrationEvent;

/// <param name="By"><c>client</c> або <c>staff</c>.</param>
[IntegrationEvent("psych.booking-cancelled")]
public sealed record BookingCancelled(Guid BookingId, string By) : ILocalIntegrationEvent;

/// <param name="By"><c>client</c> — сам працівник, <c>staff</c> — психолог свого запису, <c>lead</c> — головний за колегу.</param>
[IntegrationEvent("psych.booking-rescheduled")]
public sealed record BookingRescheduled(Guid BookingId, Guid FromBookingId, string By = "client") : ILocalIntegrationEvent;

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

/// <summary>Звільнене місце запропоновано учасникові з листа очікування (PR 4): сповіщення лише з датою, часом і форматом.</summary>
[IntegrationEvent("psych.group-offered")]
public sealed record GroupOffered(Guid ParticipantId, Guid Nonce) : ILocalIntegrationEvent;

/// <summary>
/// Скасування участі (PR 4). <c>By = event</c> — психолог скасував захід: подія на кожного учасника з рознесенням доставки в межах
/// <c>psych.groups.cancel-spread-minutes</c>.
/// </summary>
[IntegrationEvent("psych.group-cancelled")]
public sealed record GroupCancelled(Guid ParticipantId, string By, TimeSpan DeliverAfter) : ILocalIntegrationEvent, IDeferredIntegrationEvent;

/// <param name="Kind"><c>day</c> або <c>2h</c>.</param>
[IntegrationEvent("psych.group-reminder-due")]
public sealed record GroupReminderDue(Guid ParticipantId, string Kind) : ILocalIntegrationEvent;
