namespace Hrm.Modules.Notifications.Contracts;

public interface IEmailQueueProcessor
{
    /// <summary>Надсилає листи з черги; повертає кількість надісланих.</summary>
    Task<int> SendPending(CancellationToken ct = default);
}
