using Hrm.Modules.Notifications.Domain;
using Hrm.Modules.Notifications.Infrastructure;
using Hrm.Platform.Realtime;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Notifications.Application;

/// <summary>
/// Зберігає нові (і прибрані) повідомлення в застосунку й у тій самій транзакції публікує <c>inboxChanged</c> їхнім адресатам (SignalR через
/// LISTEN/NOTIFY): дзвіночок оновлюється без опитування, а повідомлення йде лише після коміту.
/// </summary>
internal static class InboxSaver
{
    public static async Task Save(NotificationsDbContext db, IRealtimePublisher realtime, CancellationToken ct)
    {
        var users = db.ChangeTracker.Entries<InboxItem>().Where(e => e.State is EntityState.Added or EntityState.Deleted)
            .Select(e => e.Entity.UserId).Distinct().ToList();
        if (users.Count == 0)
        {
            await db.SaveChangesAsync(ct);
            return;
        }
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.SaveChangesAsync(ct);
        foreach (var user in users) await realtime.Publish(db, new RealtimeMessage(user, "inboxChanged", new { }), ct);
        await tx.CommitAsync(ct);
    }
}
