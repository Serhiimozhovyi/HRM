using Hangfire;
using Hrm.Modules.Notifications;
using Hrm.Modules.Notifications.Contracts;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Modules;
using Microsoft.Extensions.Logging;

namespace Hrm.Worker.Jobs;

public sealed class OutboxDispatchJob(IFeatureToggles toggles, OutboxDispatcher dispatcher, ILogger<OutboxDispatchJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 300)]
    public async Task Run(CancellationToken ct)
    {
        if (!await toggles.IsEnabled(PlatformModule.OutboxDispatch.Key, ct)) return;
        int count;
        do
        {
            count = await dispatcher.DispatchBatch(ct);
            if (count > 0) log.LogInformation("Доставлено подій outbox: {Count}", count);
        } while (count == OutboxDispatcher.BatchSize);
    }
}

public sealed class EmailSendJob(IFeatureToggles toggles, IEmailQueueProcessor processor, ILogger<EmailSendJob> log)
{
    [DisableConcurrentExecution(timeoutInSeconds: 300)]
    public async Task Run(CancellationToken ct)
    {
        if (!await toggles.IsEnabled(NotificationsModule.EmailFeature.Key, ct)) return;
        var sent = await processor.SendPending(ct);
        if (sent > 0) log.LogInformation("Надіслано листів: {Count}", sent);
    }
}
