using Hrm.Platform.Messaging;

namespace Hrm.Modules.Compensation.Contracts;

/// <summary>Пройдене за рік навчання особи: кількість курсів і тривалість у хвилинах (курси без тривалості рахуються лише в кількості). Назв і оцінок немає.</summary>
public sealed record LearningYear(Guid PersonId, int Courses, int Minutes);

/// <summary>
/// Навчання за рік для повідомлення «Ваша загальна винагорода» (ADR-0034). Порт Compensation, реалізує Development: так Compensation не знає про нього.
/// Null — джерело вимкнено (дані невідомі); особи без навчання в результаті немає (нуль).
/// </summary>
public interface ILearningYearSource
{
    Task<IReadOnlyList<LearningYear>?> ForYear(IReadOnlyCollection<Guid> personIds, int year, CancellationToken ct = default);
}

/// <summary>Працівнику надіслано «Вашу загальну винагороду»: лише id, рік і номер надсилання (сум немає). Підписник — Notifications.</summary>
[IntegrationEvent("compensation.reward-sent")]
public sealed record RewardStatementSent(Guid StatementId, Guid PersonId, int Year, int Version) : IIntegrationEvent;
