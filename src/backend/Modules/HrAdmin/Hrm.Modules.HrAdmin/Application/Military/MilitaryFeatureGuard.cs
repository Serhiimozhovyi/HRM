using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Platform.Configuration;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.HrAdmin.Application;

/// <summary>
/// Юридичний замок військового обліку (ADR-0017, Q-06): поза Local, CI і Testing військовий облік дозволено лише з <c>HrAdmin:Military:Approval</c>
/// у конфігурації середовища (файл, переглянутий разом із кодом) — посилання на висновок юриста. Рахується один раз на процес.
/// </summary>
internal sealed class MilitaryApproval
{
    public const string ApprovalKey = "HrAdmin:Military:Approval";

    public MilitaryApproval(IConfiguration configuration, IHostEnvironment environment)
    {
        Approved = MilitaryAdapters.StubEnvironments.Contains(environment.EnvironmentName, StringComparer.OrdinalIgnoreCase)
                   || !string.IsNullOrWhiteSpace(ReviewedConfiguration.Get(configuration, ApprovalKey));
    }

    public bool Approved { get; }
}

/// <summary>
/// Замок під час увімкнення тоглу: Settings викликає <see cref="IFeatureGuard"/>, і без висновку тогол <c>hr-military</c> не вмикається (409).
/// </summary>
internal sealed class MilitaryFeatureGuard(IConfiguration configuration, IHostEnvironment environment) : IFeatureGuard
{
    public const string ApprovalKey = MilitaryApproval.ApprovalKey;

    public Task EnsureCanEnable(string key, CancellationToken ct = default)
    {
        if (key != HrControlFeatureKeys.Military) return Task.CompletedTask;
        if (!new MilitaryApproval(configuration, environment).Approved)
            throw new AppException("military_not_approved",
                "Військовий облік потребує висновку юриста: вкажіть HrAdmin:Military:Approval у конфігурації середовища (ADR-0017).", 409);
        return Task.CompletedTask;
    }
}

/// <summary>
/// Замок під час роботи: тогол міг бути ввімкнений раніше (до зміни конфігурації чи прямим записом у БД), тож кожна перевірка «військовий облік
/// увімкнено» в ендпоінтах, вхідних і джобах іде через цей шлюз. Без висновку юриста військовий облік поводиться як вимкнений, а в журнал раз на
/// процес іде попередження (без даних).
/// </summary>
internal sealed class MilitaryGate(IFeatureToggles toggles, MilitaryApproval approval, ILogger<MilitaryGate> logger)
{
    private static int _warned;

    public async Task<bool> IsOn(CancellationToken ct)
    {
        if (!await toggles.IsEnabled(HrControlFeatureKeys.Military, ct)) return false;
        if (approval.Approved) return true;
        if (Interlocked.Exchange(ref _warned, 1) == 0)
            logger.LogWarning("Тогол {Key} увімкнено без {Approval}: військовий облік працює як вимкнений", HrControlFeatureKeys.Military, MilitaryApproval.ApprovalKey);
        return false;
    }
}
