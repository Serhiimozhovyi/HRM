using Hangfire;
using Hrm.Worker.Jobs;
using Microsoft.Extensions.Hosting;

namespace Hrm.Worker;

/// <summary>Джоби реєструються завжди; кожна на кожному тіку перевіряє свій тогл.</summary>
internal sealed class RecurringJobsRegistrar(IRecurringJobManager jobs) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        jobs.AddOrUpdate<OutboxDispatchJob>("outbox-dispatch", j => j.Run(CancellationToken.None), Cron.Minutely());
        jobs.AddOrUpdate<EmailSendJob>("email-send", j => j.Run(CancellationToken.None), Cron.Minutely());
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
