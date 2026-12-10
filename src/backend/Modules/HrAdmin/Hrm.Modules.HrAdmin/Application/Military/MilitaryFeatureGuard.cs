using Hrm.Platform.Configuration;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Microsoft.Extensions.Hosting;

namespace Hrm.Modules.HrAdmin.Application;

/// <summary>
/// Юридичний замок військового обліку (ADR-0017, Q-06): поза Local, CI і Testing тогол <c>hr-military</c> не вмикається, поки в конфігурації
/// середовища (файл, переглянутий разом із кодом) немає <c>HrAdmin:Military:Approval</c> — посилання на висновок юриста. Захист у глибину:
/// викликає Settings при зміні тоглу.
/// </summary>
internal sealed class MilitaryFeatureGuard(IConfiguration configuration, IHostEnvironment environment) : IFeatureGuard
{
    public const string ApprovalKey = "HrAdmin:Military:Approval";

    public Task EnsureCanEnable(string key, CancellationToken ct = default)
    {
        if (key != Contracts.HrControlFeatureKeys.Military) return Task.CompletedTask;
        if (MilitaryAdapters.StubEnvironments.Contains(environment.EnvironmentName, StringComparer.OrdinalIgnoreCase)) return Task.CompletedTask;
        if (string.IsNullOrWhiteSpace(ReviewedConfiguration.Get(configuration, ApprovalKey)))
            throw new AppException("military_not_approved",
                "Військовий облік потребує висновку юриста: вкажіть HrAdmin:Military:Approval у конфігурації середовища (ADR-0017).", 409);
        return Task.CompletedTask;
    }
}
