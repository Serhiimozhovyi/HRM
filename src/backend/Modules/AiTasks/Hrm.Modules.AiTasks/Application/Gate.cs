using Hrm.Modules.AiTasks.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Hrm.Modules.AiTasks.Application;

/// <summary>
/// Юридичний замок (SDR-0001, залишковий ризик «правова підстава»): конфігурація середовища, не тогл у БД. Секція
/// <c>AiTasks:CandidatePersonalData</c>; змінюється лише PR у Hrm.Configuration з рев'ю.
/// </summary>
public sealed class CandidateDataOptions
{
    public const string Section = "AiTasks:CandidatePersonalData";

    public bool Approved { get; set; }

    /// <summary>Номер чи посилання на висновок юриста.</summary>
    public string ApprovalRef { get; set; } = "";
    public string ApprovedOn { get; set; } = "";

    /// <summary>true — замок діє й у Local/Testing (лише для перевірок; послаблювати замок цим ключем не можна).</summary>
    public bool Enforce { get; set; }
}

public sealed class CandidateDataGate(IOptions<CandidateDataOptions> options, IHostEnvironment environment)
{
    private static readonly string[] Open = ["Local", "Test", "Testing"];

    public CandidateDataOptions Options => options.Value;

    public bool Required => Options.Enforce || !Open.Contains(environment.EnvironmentName, StringComparer.OrdinalIgnoreCase);

    /// <summary>Local і Testing (вигадані дані) — замок відкритий завжди; інакше потрібне затвердження.</summary>
    public bool IsOpen => !Required || (Options.Approved && Validate(Options) is null);

    /// <summary>Помилка конфігурації: Approved = true без ApprovalRef і ApprovedOn. null — гаразд.</summary>
    public static string? Validate(CandidateDataOptions o) =>
        o.Approved && (string.IsNullOrWhiteSpace(o.ApprovalRef) || !DateOnly.TryParse(o.ApprovedOn, out _))
            ? $"{CandidateDataOptions.Section}: Approved = true потребує ApprovalRef (номер чи посилання на висновок юриста) і ApprovedOn (РРРР-ММ-ДД)."
            : null;
}

/// <summary>Хост не стартує, якщо замок «затверджено» без посилання на висновок і дати.</summary>
internal sealed class AiConfigurationCheck(IOptions<CandidateDataOptions> options) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        // Збірка генерує OpenAPI, запускаючи хост без конфігурації середовища (GetDocument.Insider).
        if (System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name == "GetDocument.Insider") return Task.CompletedTask;
        if (CandidateDataGate.Validate(options.Value) is { } error) throw new InvalidOperationException(error);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

public enum Availability { Available, Disabled, NotApproved }

/// <summary>Тип доступний, якщо ввімкнено <c>ai.tasks</c> і тогл типу, а для типу з ПД ще й відкрито юридичний замок.</summary>
internal sealed class AiAvailability(IFeatureToggles toggles, CandidateDataGate gate, IEnumerable<IAiTaskType> types)
{
    public IAiTaskType? Find(string type) => types.FirstOrDefault(t => t.Type == type);

    public IReadOnlyList<IAiTaskType> All => types.ToList();

    public async Task<Availability> Check(IAiTaskType type, string? subjectType, CancellationToken ct)
    {
        if (!await toggles.IsEnabled(AiFeatureKeys.Tasks, ct) || !await toggles.IsEnabled(type.FeatureKey, ct)) return Availability.Disabled;
        var readsCandidates = subjectType is null ? type.ContainsCandidatePersonalData : type.ReadsCandidateData(subjectType);
        return readsCandidates && !gate.IsOpen ? Availability.NotApproved : Availability.Available;
    }
}

/// <summary>Захист у глибину: вмикання тогла типу з ПД кандидатів — 409, поки замок не відкрито (SetToggleHandler).</summary>
internal sealed class CandidateDataFeatureGuard(CandidateDataGate gate, IEnumerable<IAiTaskType> types) : IFeatureGuard
{
    public Task EnsureCanEnable(string key, CancellationToken ct = default)
    {
        if (!gate.IsOpen && types.Any(t => t.ContainsCandidatePersonalData && t.FeatureKey == key))
            throw new AppException("ai_pd_not_approved",
                "Тип AI-задач обробляє персональні дані кандидатів: потрібен висновок юриста (AiTasks:CandidatePersonalData у конфігурації середовища).", 409);
        return Task.CompletedTask;
    }
}
