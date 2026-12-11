using System.Globalization;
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
    public CandidateDataOptions Options => options.Value;

    /// <summary>Замок діє скрізь, крім Local і Testing (вигадані дані); <c>Enforce</c> вмикає його й там.</summary>
    public bool Required => Options.Enforce || !AiEnvironments.IsRelaxed(environment);

    /// <summary>Local і Testing — замок відкритий завжди; інакше потрібне затвердження.</summary>
    public bool IsOpen => !Required || (Options.Approved && Validate(Options) is null);

    /// <summary>Помилка конфігурації: Approved = true без ApprovalRef і ApprovedOn (РРРР-ММ-ДД). null — гаразд.</summary>
    public static string? Validate(CandidateDataOptions o) =>
        o.Approved && (string.IsNullOrWhiteSpace(o.ApprovalRef)
            || !DateOnly.TryParseExact(o.ApprovedOn, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            ? $"{CandidateDataOptions.Section}: Approved = true потребує ApprovalRef (номер чи посилання на висновок юриста) і ApprovedOn (РРРР-ММ-ДД)."
            : null;

    /// <summary>
    /// Ознаки продакшну в середовищі, де замок відкритий за назвою (Local/Testing): БД не на localhost або https-адреса
    /// порталу кандидата не на localhost. null — ознак немає.
    /// </summary>
    public static string? ProductionMarkers(IConfiguration configuration)
    {
        var markers = new List<string>();
        var cs = configuration.GetConnectionString("Hrm");
        if (!string.IsNullOrWhiteSpace(cs))
        {
            string? hosts = null;
            try { hosts = new Npgsql.NpgsqlConnectionStringBuilder(cs).Host; }
            catch (ArgumentException) { }
            if (hosts is not null && hosts.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Any(h => !IsLocalHost(h.Split(':')[0])))
                markers.Add("ConnectionStrings:Hrm вказує не на localhost");
        }
        if (Uri.TryCreate(configuration["Portal:PublicBaseUrl"], UriKind.Absolute, out var portal)
            && portal.Scheme == Uri.UriSchemeHttps && !IsLocalHost(portal.Host))
            markers.Add("Portal:PublicBaseUrl — зовнішня https-адреса");
        return markers.Count == 0 ? null : string.Join("; ", markers);
    }

    private static bool IsLocalHost(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
        || host.Equals("host.docker.internal", StringComparison.OrdinalIgnoreCase)
        || (System.Net.IPAddress.TryParse(host.Trim('[', ']'), out var ip) && System.Net.IPAddress.IsLoopback(ip));

    /// <summary>
    /// Затвердження (Approved, ApprovalRef, ApprovedOn) читається лише з JSON-файлів конфігурації (Hrm.Configuration, PR з
    /// рев'ю): змінні середовища, аргументи командного рядка й Key Vault його не перекривають. Enforce (лише посилює замок)
    /// — з будь-якого джерела.
    /// </summary>
    public static void Bind(CandidateDataOptions options, IConfiguration configuration)
    {
        options.Enforce = configuration.GetSection(CandidateDataOptions.Section).GetValue<bool>(nameof(CandidateDataOptions.Enforce));
        if (configuration is not IConfigurationRoot) return;
        string? Read(string key) => Hrm.Platform.Configuration.ReviewedConfiguration.Get(configuration, $"{CandidateDataOptions.Section}:{key}");
        options.Approved = bool.TryParse(Read(nameof(CandidateDataOptions.Approved)), out var approved) && approved;
        options.ApprovalRef = Read(nameof(CandidateDataOptions.ApprovalRef)) ?? "";
        options.ApprovedOn = Read(nameof(CandidateDataOptions.ApprovedOn)) ?? "";
    }
}

/// <summary>
/// Хост не стартує, якщо замок «затверджено» без посилання на висновок і дати, або якщо середовище за назвою Local/Testing
/// (замок відкритий) має ознаки продакшну.
/// </summary>
internal sealed class AiConfigurationCheck(
    IOptions<CandidateDataOptions> options, CandidateDataGate gate, IConfiguration configuration, IServiceScopeFactory scopes) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        // Збірка генерує OpenAPI, запускаючи хост без конфігурації середовища (GetDocument.Insider).
        if (System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name == "GetDocument.Insider") return Task.CompletedTask;
        if (CandidateDataGate.Validate(options.Value) is { } error) throw new InvalidOperationException(error);
        // Інваріант веб-читання: тип, що читає ПД кандидатів, не оголошує доменів (типи — scoped: залежать від DbContext модуля).
        using (var scope = scopes.CreateScope())
            if (AiWebDomains.RegistrationError(scope.ServiceProvider.GetServices<IAiTaskType>()) is { } webError) throw new InvalidOperationException(webError);
        if (!gate.Required && CandidateDataGate.ProductionMarkers(configuration) is { } markers)
            throw new InvalidOperationException(
                $"Юридичний замок AI відкритий за назвою середовища (Local/Testing), але конфігурація схожа на продакшн: {markers}. " +
                "Вкажіть справжнє середовище або AiTasks:CandidatePersonalData:Enforce = true.");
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
