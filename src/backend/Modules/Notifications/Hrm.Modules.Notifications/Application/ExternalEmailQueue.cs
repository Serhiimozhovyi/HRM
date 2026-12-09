using Hrm.Modules.Notifications.Contracts;
using Hrm.Modules.Notifications.Domain;
using Hrm.Modules.Notifications.Infrastructure;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Notifications.Application;

internal sealed class ExternalEmailQueue(NotificationsDbContext db, IFieldProtector protector) : IExternalEmailQueue
{
    public async Task<bool> Enqueue(
        string templateCode, string toEmail, IReadOnlyDictionary<string, string> model, string dedupeKey, bool containsSecret = false,
        CancellationToken ct = default)
    {
        if (!await Stage(templateCode, toEmail, model, dedupeKey, containsSecret, ct)) return false;
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>
    /// Як <see cref="Enqueue"/>, але без SaveChanges: для обробників подій самої Notifications, що зберігають усе одним
    /// SaveChanges у кінці (inbox-запис ідемпотентності й публікація inboxChanged — в одній транзакції з листами).
    /// </summary>
    public async Task<bool> Stage(
        string templateCode, string toEmail, IReadOnlyDictionary<string, string> model, string dedupeKey, bool containsSecret, CancellationToken ct)
    {
        if (db.ChangeTracker.Entries<EmailOutboxItem>().Any(e => e.State == EntityState.Added && e.Entity.ToEmail == toEmail && e.Entity.DedupeKey == dedupeKey))
            return false;
        if (await db.EmailOutbox.AnyAsync(e => e.ToEmail == toEmail && e.DedupeKey == dedupeKey, ct)) return false;
        var template = await db.Templates.AsNoTracking().FirstOrDefaultAsync(t => t.Code == templateCode && t.Channel == Channels.Email, ct);
        if (template is null) return false;
        var subject = Scribe.Render(template.Subject, model);
        var body = Scribe.Render(template.Body, model);
        db.EmailOutbox.Add(containsSecret
            ? EmailOutboxItem.WithSecret(toEmail, subject, body, dedupeKey, (text, context) => protector.Protect(text, context))
            : new EmailOutboxItem(null, toEmail, subject, body, dedupeKey, RecipientKinds.ExternalEmail));
        return true;
    }

    public async Task<int> Forget(IReadOnlyCollection<string> dedupeKeys, CancellationToken ct = default)
    {
        if (dedupeKeys.Count == 0) return 0;
        var rows = await db.EmailOutbox.Where(e => e.RecipientKind == RecipientKinds.ExternalEmail && dedupeKeys.Contains(e.DedupeKey)).ToListAsync(ct);
        if (rows.Count == 0) return 0;
        db.EmailOutbox.RemoveRange(rows);
        await db.SaveChangesAsync(ct);
        return rows.Count;
    }
}
