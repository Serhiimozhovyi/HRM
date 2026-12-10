using Hrm.Modules.Processes.Application;
using Hrm.Modules.Processes.Contracts;
using Hrm.Modules.Processes.Endpoints;
using Hrm.Modules.Processes.Infrastructure;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Modules;
using Hrm.Platform.Persistence;
using Hrm.Platform.Work;

namespace Hrm.Modules.Processes;

/// <summary>
/// Processes (схема <c>proc</c>, ADR-0016): міст до процесу. Порт <see cref="IProcessEngine"/>, ручний рушій (один крок «погоджено /
/// відхилено» з вхідними HRM) і рушій AI BPMS за тоглом (поки лише <c>StubBpmsClient</c> у Local і Testing). Зміст запитів, суми й ПД лишаються
/// в модулі-власнику. Не посилається на жоден доменний модуль.
/// </summary>
public sealed class ProcessesModule : ModuleBase
{
    public static readonly FeatureDefinition BpmsFeature = new(
        ProcessesFeatureKeys.Bpms, "—", "Процеси: рушій AI BPMS",
        "Спрямовує процеси, ключі яких є в Settings processes.bpms-keys, в AI BPMS замість ручного погодження. Вимкнено скрізь: реального клієнта BPMS немає (Q-83), заглушка працює лише в Local і Testing, а IFeatureGuard не дає ввімкнути тогл поза ними.");

    public override string Name => "Processes";
    public override string Schema => "proc";
    public override Type DbContextType => typeof(ProcessesDbContext);

    public override IReadOnlyList<FeatureDefinition> Features => [BpmsFeature];

    public override IReadOnlyList<Permission> Permissions =>
    [
        new(ProcessesPermissionCodes.RunManage, "Запуски процесів із проблемою BPMS і перехід на ручне погодження")
    ];

    public override void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddHrmDbContext<ProcessesDbContext>(configuration, Schema);
        services.AddIntegrationEvents(typeof(ProcessCompleted).Assembly);
        if (BpmsClients.IsStub(configuration)) services.AddScoped<IBpmsClient, StubBpmsClient>();
        services.AddScoped<ProcessEngine>();
        services.AddScoped<IProcessEngine>(sp => sp.GetRequiredService<ProcessEngine>());
        services.AddScoped<IManualApprovals, ManualApprovals>();
        services.AddScoped<ProcessCallbackSink>();
        services.AddScoped<ProcessRetry>();
        services.AddScoped<IProcessJobs, ProcessJobs>();
        services.AddScoped<IPendingActionSource, ProcessesActionSource>();
        services.AddScoped<IFeatureGuard, BpmsFeatureGuard>();
        services.AddHostedService<BpmsClientStartupCheck>();
        services.AddHandlersFrom(typeof(ProcessesModule).Assembly);
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints) => ProcessesEndpoints.Map(endpoints);
}
