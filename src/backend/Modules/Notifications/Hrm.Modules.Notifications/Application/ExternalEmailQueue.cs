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

    /// <summary>
    /// Пакетний <see cref="Stage"/> для розсилки на багато адрес (кожна зі своїм ключем): шаблон читається один раз, наявні ключі — одним запитом на 1000
    /// ключів, а не запитом і скануванням ChangeTracker на кожного одержувача. Повертає кількість нових листів (без SaveChanges).
    /// </summary>
    public async Task<int> StageMany(
        string templateCode, IReadOnlyDictionary<string, string> model, IReadOnlyList<(string Email, string DedupeKey)> recipients, CancellationToken ct)
    {
        if (recipients.Count == 0) return 0;
        var template = await db.Templates.AsNoTracking().FirstOrDefaultAsync(t => t.Code == templateCode && t.Channel == Channels.Email, ct);
        if (template is null) return 0;
        var keys = recipients.Select(r => r.DedupeKey).Distinct().ToList();
        var existing = new HashSet<(string, string)>();
        foreach (var chunk in keys.Chunk(1000))
            foreach (var row in await db.EmailOutbox.AsNoTracking().Where(e => chunk.Contains(e.DedupeKey)).Select(e => new { e.ToEmail, e.DedupeKey }).ToListAsync(ct))
                existing.Add((row.ToEmail, row.DedupeKey));
        var keySet = keys.ToHashSet();
        foreach (var e in db.ChangeTracker.Entries<EmailOutboxItem>().Where(e => e.State == EntityState.Added && keySet.Contains(e.Entity.DedupeKey)))
            existing.Add((e.Entity.ToEmail, e.Entity.DedupeKey));
        // Ключ уже використано (навіть зі стертою адресою після ретенції) — лист не дублюється.
        var usedKeys = existing.Select(x => x.Item2).ToHashSet();
        var subject = Scribe.Render(template.Subject, model);
        var body = Scribe.Render(template.Body, model);
        var added = 0;
        foreach (var (email, key) in recipients)
        {
            if (usedKeys.Contains(key) || !existing.Add((email, key))) continue;
            usedKeys.Add(key);
            db.EmailOutbox.Add(new EmailOutboxItem(null, email, subject, body, key, RecipientKinds.ExternalEmail, templateCode));
            added++;
        }
        return added;
    }

    public async Task<string?> Status(string dedupeKey, CancellationToken ct = default)
    {
        var status = await db.EmailOutbox.AsNoTracking().Where(e => e.RecipientKind == RecipientKinds.ExternalEmail && e.DedupeKey == dedupeKey)
            .OrderByDescending(e => e.CreatedAt).Select(e => e.Status).FirstOrDefaultAsync(ct);
        return status is "pending" or "sending" ? "queued" : status;
    }

    /// <summary>Прибирає ще не надіслані листи за префіксом ключа (без SaveChanges): джерело відкликало зміст, поки лист чекав у черзі.</summary>
    public async Task Withdraw(string keyPrefix, CancellationToken ct) =>
        db.EmailOutbox.RemoveRange(await db.EmailOutbox
            .Where(e => e.RecipientKind == RecipientKinds.ExternalEmail && e.Status == "pending" && e.DedupeKey.StartsWith(keyPrefix)).ToListAsync(ct));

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
