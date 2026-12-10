using Hrm.Modules.Processes.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Microsoft.Extensions.Hosting;

namespace Hrm.Modules.Processes.Application;

/// <summary>Значення <c>Processes:Bpms:Client</c>. Реального клієнта поки немає (Q-83): лише заглушка.</summary>
public static class BpmsClients
{
    public const string Stub = "Stub";

    public static bool IsStub(IConfiguration configuration) =>
        string.Equals(configuration["Processes:Bpms:Client"]?.Trim(), Stub, StringComparison.OrdinalIgnoreCase);

    /// <summary>Заглушка дозволена лише в Local і Testing: вигадані <c>external_id</c> не мають потрапити на інші середовища.</summary>
    public static bool StubAllowed(string environmentName) =>
        string.Equals(environmentName, "Local", StringComparison.OrdinalIgnoreCase)
        || string.Equals(environmentName, "Testing", StringComparison.OrdinalIgnoreCase);
}

public sealed record BpmsStartRequest(string ProcessKey, Guid RunId, Guid CorrelationId, IReadOnlyDictionary<string, string> Data);

public sealed record BpmsStartResult(string ExternalId);

/// <summary>
/// Внутрішній клієнт AI BPMS (ADR-0016). Контракт BPMS невідомий (Q-83): реальний клієнт змінить лише цю реалізацію, але не порт
/// <see cref="IProcessEngine"/>. Payload — лише <see cref="ProcessStart.Data"/> (коди й id).
/// </summary>
internal interface IBpmsClient
{
    Task<BpmsStartResult> Start(BpmsStartRequest request, CancellationToken ct);
    Task Cancel(string externalId, CancellationToken ct);
}

/// <summary>
/// Заглушка: нікуди не ходить, повертає вигаданий <c>external_id</c>. Реєструється лише за <c>Processes:Bpms:Client = Stub</c> (Local і Testing).
/// <c>Processes:Bpms:StubFailures</c> (<c>start</c>, <c>cancel</c> через кому) імітує недоступний BPMS — для перевірки повторів і запасного шляху.
/// </summary>
internal sealed class StubBpmsClient(IConfiguration configuration) : IBpmsClient
{
    public Task<BpmsStartResult> Start(BpmsStartRequest request, CancellationToken ct) =>
        Fails("start") ? throw new HttpRequestException("stub_unavailable") : Task.FromResult(new BpmsStartResult($"stub-{request.RunId:N}"));

    public Task Cancel(string externalId, CancellationToken ct) => Fails("cancel") ? throw new HttpRequestException("stub_unavailable") : Task.CompletedTask;

    private bool Fails(string operation) =>
        (configuration["Processes:Bpms:StubFailures"] ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Contains(operation, StringComparer.OrdinalIgnoreCase);
}

/// <summary>Перевірка старту (Web, Worker): заглушка BPMS лише в Local і Testing. Інакше хост не стартує.</summary>
internal sealed class BpmsClientStartupCheck(IConfiguration configuration, IHostEnvironment environment) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var client = configuration["Processes:Bpms:Client"]?.Trim();
        if (string.IsNullOrEmpty(client)) return Task.CompletedTask;
        if (!BpmsClients.IsStub(configuration))
            throw new InvalidOperationException($"Processes:Bpms:Client = «{client}»: реального клієнта BPMS ще немає (Q-83), дозволено лише Stub.");
        if (!BpmsClients.StubAllowed(environment.EnvironmentName))
            throw new InvalidOperationException(
                $"Processes:Bpms:Client = Stub заборонено в середовищі {environment.EnvironmentName}: заглушка лише для Local і Testing.");
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>
/// Захист у глибину: тогл <c>processes.bpms</c> не вмикається без клієнта BPMS і поза Local/Testing, поки клієнт — заглушка
/// (SetToggleHandler відповідає 409).
/// </summary>
public sealed class BpmsFeatureGuard(IConfiguration configuration, IHostEnvironment environment) : IFeatureGuard
{
    public Task EnsureCanEnable(string key, CancellationToken ct = default)
    {
        if (key != ProcessesFeatureKeys.Bpms) return Task.CompletedTask;
        if (!BpmsClients.IsStub(configuration))
            throw new AppException("bpms_client_missing", "Клієнта AI BPMS не налаштовано (Processes:Bpms:Client): тогл увімкнути не можна.", 409);
        if (!BpmsClients.StubAllowed(environment.EnvironmentName))
            throw new AppException("bpms_stub_forbidden",
                "Клієнт AI BPMS — заглушка: тогл вмикається лише в Local і Testing, доки не з'явиться реальний клієнт.", 409);
        return Task.CompletedTask;
    }
}
