using System.Text.RegularExpressions;
using Hrm.Platform.Messaging;

namespace Hrm.Modules.Processes.Contracts;

/// <summary>Рушії процесу: ручний (один крок «погоджено / відхилено», вхідні HRM) і AI BPMS (за тоглом, ADR-0016).</summary>
public static class ProcessEngines
{
    public const string Manual = "manual";
    public const string Bpms = "bpms";
}

public static class ProcessRunStatuses
{
    public const string Starting = "starting";
    public const string Running = "running";
    public const string Completed = "completed";
    public const string Cancelled = "cancelled";
}

public static class ProcessOutcomes
{
    public const string Approved = "approved";
    public const string Rejected = "rejected";
    public const string Cancelled = "cancelled";

    public static readonly IReadOnlyList<string> All = [Approved, Rejected, Cancelled];
}

public static class ProcessesFeatureKeys
{
    public const string Bpms = "processes.bpms";
}

public static class ProcessesPermissionCodes
{
    /// <summary>Запуски з проблемою BPMS і перехід на ручне погодження.</summary>
    public const string RunManage = "processes.run.manage";
}

/// <summary>
/// Запуск процесу. <see cref="Data"/> — лише id, дати, числа й коди (<see cref="ProcessStartRules"/>): без ПІБ, сум і коментарів.
/// <see cref="Title"/> і <see cref="Subject"/> модуль-власник складає без ПІБ (назва виду, номер, посада, підрозділ). <see cref="Link"/> —
/// маршрут SPA на екран дії. <see cref="ExcludedUserIds"/> — хто не має бачити й вирішувати крок, крім ініціатора (наприклад, суб'єкт запиту
/// про себе): ні вхідних, ні Claim/Decide (404), ні списку адміністратора.
/// </summary>
public sealed record ProcessStart(
    string ProcessKey, string SourceModule, Guid CorrelationId, Guid DepartmentId, string DecidePermission, Guid InitiatorUserId,
    string Title, string Subject, string Link, DateOnly? DueOn, IReadOnlyDictionary<string, string> Data, IReadOnlyCollection<Guid>? ExcludedUserIds = null);

public sealed record ProcessStarted(Guid RunId, string Engine, string Status);

/// <summary>Стан запуску для модуля-власника. <see cref="DecisionComment"/> розшифровується лише тут (Get); у подіях його немає.</summary>
public sealed record ProcessRunInfo(
    Guid RunId, string Engine, string Status, string? Outcome, Guid? AssigneeUserId, DateTimeOffset? ClaimedAt, Guid? DecidedByUserId,
    DateTimeOffset? DecidedAt, string? DecisionComment, DateTimeOffset? CompletedAt, Guid CorrelationId = default);

public sealed record ManualStepResult(Guid RunId, string Status, string? Outcome, Guid? AssigneeUserId, DateTimeOffset? DecidedAt);

/// <summary>Порт процесу (ADR-0016). Один код модуля-власника для ручного рушія й BPMS.</summary>
public interface IProcessEngine
{
    /// <summary>Ідемпотентно за (<see cref="ProcessStart.SourceModule"/>, <see cref="ProcessStart.CorrelationId"/>).</summary>
    Task<ProcessStarted> Start(ProcessStart start, CancellationToken ct = default);

    /// <summary>
    /// Ідемпотентно; завершений запуск не змінює. Якщо BPMS не прийняв скасування, запуск лишається відкритим із позначкою «скасування
    /// запитано», а повтор з наростаючою паузою веде <c>processes-sync</c> (виклик не кидає).
    /// </summary>
    Task Cancel(Guid runId, CancellationToken ct = default);

    /// <summary>
    /// Запуски модуля-власника за кореляціями (довершення збою «запуск створено, а власник його не записав», наприклад при скасуванні під час
    /// запуску).
    /// </summary>
    Task<IReadOnlyList<ProcessRunInfo>> FindByCorrelation(string sourceModule, IReadOnlyCollection<Guid> correlationIds, CancellationToken ct = default);

    Task<IReadOnlyList<ProcessRunInfo>> Get(IReadOnlyCollection<Guid> runIds, CancellationToken ct = default);

    /// <summary>Ретенція власника: стирає коментар рішення й тему. Ідемпотентно.</summary>
    Task Purge(Guid runId, CancellationToken ct = default);
}

/// <summary>
/// Крок ручного рушія. Дозвіл і область беруться з <see cref="ProcessStart.DecidePermission"/> і <see cref="ProcessStart.DepartmentId"/> запуску
/// (IDataScope поточного користувача). Чужий запуск не відрізняється від неіснуючого: 404 <c>run_not_found</c>.
/// </summary>
public interface IManualApprovals
{
    Task<bool> CanDecide(Guid runId, CancellationToken ct = default);

    /// <summary>«Взяти в роботу»: крок лишається лише у вхідних того, хто взяв.</summary>
    Task<ManualStepResult> Claim(Guid runId, CancellationToken ct = default);

    /// <summary>409 <c>self_approval</c> для ініціатора; 422 <c>comment_required</c> для відхилення без коментаря. Пише <see cref="ProcessCompleted"/> в outbox.</summary>
    Task<ManualStepResult> Decide(Guid runId, bool approve, string? comment, CancellationToken ct = default);
}

/// <summary>Запуск завершено (рішення, результат BPMS або скасування). Лише id, коди й час: без коментарів.</summary>
[IntegrationEvent("processes.completed")]
public sealed record ProcessCompleted(
    Guid RunId, string SourceModule, string ProcessKey, Guid CorrelationId, string Outcome, Guid? DecidedByUserId, DateTimeOffset CompletedAt)
    : IIntegrationEvent;

/// <summary>Службові операції Processes для Worker (<c>processes-sync</c>): повтор запусків і скасувань у BPMS, ретенція закритих запусків.</summary>
public interface IProcessJobs
{
    /// <summary>Повертає кількість запусків, оброблених у цьому проході.</summary>
    Task<int> Sync(CancellationToken ct = default);
}

/// <summary>Правила <see cref="ProcessStart.Data"/>: ключі й значення — коди (<c>^[a-z0-9_.:-]{1,64}$</c>), числа з копійками відхиляються.</summary>
public static partial class ProcessStartRules
{
    public const int MaxEntries = 20;

    [GeneratedRegex("^[a-z0-9_.:-]{1,64}$")]
    private static partial Regex Code();

    [GeneratedRegex(@"^\d+[.,]\d+$")]
    private static partial Regex Kopecks();

    /// <summary>Порожній список — дані допустимі. Значення помилок не містять самих значень (вони можуть бути ПД).</summary>
    public static IReadOnlyList<string> Check(IReadOnlyDictionary<string, string>? data)
    {
        var errors = new List<string>();
        if (data is null) return errors;
        if (data.Count > MaxEntries) errors.Add($"Не більше {MaxEntries} полів.");
        foreach (var (key, value) in data)
        {
            if (!Code().IsMatch(key)) errors.Add("Ключ поля не є кодом.");
            if (!Code().IsMatch(value ?? "")) errors.Add($"Значення «{key}» має бути кодом, id чи датою без пробілів.");
            else if (Kopecks().IsMatch(value!)) errors.Add($"Значення «{key}» схоже на суму з копійками.");
        }
        return errors;
    }
}

/// <summary>Маркер збірки для тестів меж модулів.</summary>
public static class AssemblyMarker;
