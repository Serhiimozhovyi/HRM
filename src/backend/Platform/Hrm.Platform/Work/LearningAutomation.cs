namespace Hrm.Platform.Work;

/// <summary>
/// Кого виключено з автоматизації навчання й адаптації (БВ-7). Платформний порт, як <see cref="IPendingActionSource"/>: власник рішення
/// (Onboarding) реалізує, споживач автоматики (Development) питає перед автопризначенням і нагадуванням; ребер графа модулів не додає.
/// Назовні лише «так/ні»: причину виключення порт не віддає.
/// </summary>
public interface IAutomationExclusions
{
    Task<bool> IsExcluded(Guid personId, CancellationToken ct = default);
}

/// <summary>Наставник новачка: справа адаптації й обліковий запис наставника.</summary>
public sealed record MentorAssignment(Guid CaseId, Guid MentorUserId);

/// <summary>
/// Хто зараз наставник новачка (Розвиток БВ-4, Q-179). Платформний порт за тим самим правилом: Onboarding віддає лише id, Development вирішує, чи є правило навчання.
/// Наставників кадрового резерву тут немає: вони закриті (Q-178).
/// </summary>
public interface IMentorAssignments
{
    Task<IReadOnlyList<MentorAssignment>> Active(CancellationToken ct = default);
}

public static class AutomationExclusionsExtensions
{
    /// <summary>Модуля-власника в цьому хості може не бути: тоді нікого не виключено.</summary>
    public static async Task<bool> Covers(this IEnumerable<IAutomationExclusions> sources, Guid personId, CancellationToken ct = default)
    {
        foreach (var source in sources)
            if (await source.IsExcluded(personId, ct)) return true;
        return false;
    }
}
