using Hrm.Modules.Development.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Microsoft.Extensions.Hosting;

namespace Hrm.Modules.Development.Application;

/// <summary>
/// Замок під час увімкнення <c>development.lms-sync</c> (Settings викликає <see cref="IFeatureGuard"/>): без адаптера, який що-небудь синхронізує, тогол не вмикається (409).
/// <c>manual</c> — синхронізувати нічого; <c>moodle</c> — ще не реалізовано; <c>stub</c> — лише Local і Testing.
/// </summary>
internal sealed class LmsFeatureGuard(IConfiguration configuration, IHostEnvironment environment) : IFeatureGuard
{
    public Task EnsureCanEnable(string key, CancellationToken ct = default)
    {
        if (key != DevelopmentFeatureKeys.LmsSync) return Task.CompletedTask;
        var reason = LmsAdapters.SyncBlockedReason(LmsAdapters.Adapter(configuration), environment.EnvironmentName, LmsAdapters.AllowStubFlag(configuration));
        if (reason is null) return Task.CompletedTask;
        var message = reason switch
        {
            "lms_sync_manual" => "Адаптер LMS «manual» нічого не синхронізує: каталог і проходження завантажує адміністратор файлом.",
            "lms_sync_not_implemented" => "Адаптер LMS «moodle» ще не реалізовано (Q-99): синхронізацію ввімкнути не можна.",
            "lms_sync_stub_forbidden" => "Заглушка LMS дозволена лише в Local і Testing з Development:Lms:AllowStub=true.",
            _ => "Невідомий адаптер LMS."
        };
        throw new AppException(reason, message, 409);
    }
}

/// <summary>Перевірка старту (Web і Worker): заглушка LMS не стартує поза Local, CI, Testing чи без <c>Development:Lms:AllowStub=true</c> (Production).</summary>
public sealed class LmsAdapterStartupCheck(IConfiguration configuration, IHostEnvironment environment) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        LmsAdapters.Validate(LmsAdapters.Adapter(configuration), environment.EnvironmentName, LmsAdapters.AllowStubFlag(configuration));
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
