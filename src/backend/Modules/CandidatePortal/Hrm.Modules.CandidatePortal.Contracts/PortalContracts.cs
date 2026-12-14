using Hrm.Platform.Messaging;

namespace Hrm.Modules.CandidatePortal.Contracts;

public static class QuestionnaireStatuses
{
    public const string Sent = "sent";
    public const string Opened = "opened";
    public const string Submitted = "submitted";
    public const string Verified = "verified";
    public const string Transferred1C = "transferred_1c";
}

/// <summary>Кандидат надіслав анкету. Лише ідентифікатори: зміст анкети події не несе.</summary>
[IntegrationEvent("portal.questionnaire-submitted")]
public sealed record QuestionnaireSubmitted(Guid QuestionnaireId, Guid CandidateId, Guid ApplicationId, Guid VacancyId, Guid DepartmentId)
    : IIntegrationEvent;

/// <summary>Кадровик позначив анкету «перевірено».</summary>
[IntegrationEvent("portal.questionnaire-verified")]
public sealed record QuestionnaireVerified(Guid QuestionnaireId, Guid CandidateId, Guid ApplicationId, Guid VacancyId, Guid DepartmentId)
    : IIntegrationEvent;

/// <summary>
/// Лист кандидату (посилання на анкету або код підтвердження) чекає постановки в чергу. Секрет у події не йде: він
/// зашифрований у рядку <c>portal.outgoing_email</c>, обробник у Worker розшифровує його й ставить лист у Notifications.
/// </summary>
[IntegrationEvent("portal.email-requested")]
public sealed record PortalEmailRequested(Guid OutgoingEmailId) : IIntegrationEvent;

/// <summary>Щоденна задача Worker (джоба portal-retention).</summary>
public interface IPortalJobs
{
    /// <summary>
    /// Знеособлює анкети заявок, закритих без найму (відмова, зняття) довше за строк Settings <c>portal.retention-days</c>,
    /// і видаляє їхні документи (файли фізично). Анкети активних і найнятих заявок не видаляються. Повертає кількість.
    /// </summary>
    Task<int> PurgeExpired(CancellationToken ct = default);

    /// <summary>Шифрує значення полів Protected, збережені відкритим текстом (ідемпотентно). Повертає кількість анкет.</summary>
    Task<int> ProtectPlaintextFields(CancellationToken ct = default);
}

/// <summary>
/// Порт, який реалізує Candidate Portal: <c>person_id</c> («майбутній працівник» в Org) за заявкою, якщо анкету вже
/// зареєстровано. Без перевірки прав: викликач (Onboarding) сам обмежує доступ. Null — анкети чи особи ще немає.
/// </summary>
public interface IFutureEmployeeLookup
{
    Task<Guid?> Get(Guid applicationId, CancellationToken ct = default);
}
