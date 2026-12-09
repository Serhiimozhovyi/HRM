using Hrm.Modules.Notifications.Contracts;
using Hrm.Modules.Notifications.Domain;
using Hrm.Modules.Notifications.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Notifications.Application;

internal sealed class ExternalEmailQueue(NotificationsDbContext db) : IExternalEmailQueue
{
    public async Task<bool> Enqueue(string templateCode, string toEmail, IReadOnlyDictionary<string, string> model, string dedupeKey, CancellationToken ct = default)
    {
        if (await db.EmailOutbox.AnyAsync(e => e.ToEmail == toEmail && e.DedupeKey == dedupeKey, ct)) return false;
        var template = await db.Templates.AsNoTracking().FirstOrDefaultAsync(t => t.Code == templateCode && t.Channel == Channels.Email, ct);
        if (template is null) return false;
        db.EmailOutbox.Add(new EmailOutboxItem(null, toEmail, Scribe.Render(template.Subject, model), Scribe.Render(template.Body, model),
            dedupeKey, RecipientKinds.ExternalEmail));
        await db.SaveChangesAsync(ct);
        return true;
    }
}
