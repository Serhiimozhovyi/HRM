using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Notifications.Contracts;
using Hrm.Modules.Notifications.Domain;
using Hrm.Modules.Notifications.Infrastructure;
using Hrm.Platform.Features;
using Hrm.Platform.Realtime;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Hrm.Modules.Notifications.Application;

internal sealed class UserNotifications(NotificationsDbContext db, IAccessDirectory access, IRealtimePublisher realtime)
    : IUserNotifications
{
    private static readonly Dictionary<string, string> Links = new()
    {
        [CareTemplateCodes.BookingConfirmed] = "/care/bookings",
        [CareTemplateCodes.BookingCancelled] = "/care/bookings",
        [CareTemplateCodes.BookingRescheduled] = "/care/bookings",
        [CareTemplateCodes.Reminder] = "/care/bookings",
        [CareTemplateCodes.SeatOffered] = "/care/bookings",
        [CareTemplateCodes.StaffNewBooking] = "/psych/schedule",
        [CareTemplateCodes.StaffBookingCancelled] = "/psych/schedule",
        [CareTemplateCodes.StaffDay] = "/psych/schedule"
    };

    public async Task<int> SendToHolders(
        string permission, Guid departmentId, string templateCode, IReadOnlyDictionary<string, string> model, string dedupeKey,
        CancellationToken ct = default) =>
        await Send((await access.FindUsersByPermission(permission, departmentId, ct)).Select(u => u.UserId).Distinct().ToList(), templateCode, model, dedupeKey, ct);

    public async Task<int> Send(
        IReadOnlyCollection<Guid> userIds, string templateCode, IReadOnlyDictionary<string, string> model, string dedupeKey,
        CancellationToken ct = default)
    {
        if (templateCode.StartsWith(CareTemplateCodes.Prefix, StringComparison.Ordinal)
            && model.Keys.Any(k => !CareTemplateCodes.AllowedModelKeys.Contains(k)))
            throw new ArgumentException($"Шаблон {templateCode} приймає лише змінні {string.Join(", ", CareTemplateCodes.AllowedModelKeys)}.", nameof(model));
        MilitaryTemplateCodes.EnsureModel(templateCode, model.Keys);
        VeteranTemplateCodes.EnsureModel(templateCode, model.Keys);
        ReportsTemplateCodes.EnsureModel(templateCode, model.Keys);
        if (userIds.Count == 0) return 0;

        var templates = await db.Templates.AsNoTracking().Where(t => t.Code == templateCode).ToListAsync(ct);
        var users = await access.GetUsers(userIds, ct);
        var link = Links.GetValueOrDefault(templateCode) ?? model.GetValueOrDefault("link");
        var added = 0;
        foreach (var user in users)
        {
            if (templates.FirstOrDefault(t => t.Channel == Channels.InApp) is { } inApp
                && !await db.InboxItems.AnyAsync(i => i.UserId == user.UserId && i.DedupeKey == dedupeKey, ct))
            {
                db.InboxItems.Add(new InboxItem(user.UserId, Scribe.Render(inApp.Subject, model), Scribe.Render(inApp.Body, model), link, dedupeKey, templateCode));
                added++;
            }
            if (templates.FirstOrDefault(t => t.Channel == Channels.Email) is { } email && !string.IsNullOrWhiteSpace(user.Email)
                && !await db.EmailOutbox.AnyAsync(e => e.ToEmail == user.Email && e.DedupeKey == dedupeKey, ct))
            {
                db.EmailOutbox.Add(new EmailOutboxItem(user.UserId, user.Email, Scribe.Render(email.Subject, model), Scribe.Render(email.Body, model),
                    dedupeKey, RecipientKinds.User, templateCode));
                added++;
            }
        }
        if (added == 0) return 0;
        try
        {
            await InboxSaver.Save(db, realtime, ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Паралельний повтор уже поставив повідомлення з тим самим ключем: ідемпотентність за ключем.
            db.ChangeTracker.Clear();
            return 0;
        }
        return added;
    }
}

internal sealed class NotificationJobs(NotificationsDbContext db, ISettings settings, TimeProvider time) : INotificationJobs
{
    private const int Batch = 500;

    public async Task<int> PurgeCareMessages(CancellationToken ct = default)
    {
        var days = Math.Max(1, await settings.Get("notify.care-retention-days", 30, ct));
        var cutoff = time.GetUtcNow().AddDays(-days);
        var total = 0;
        while (true)
        {
            var inbox = await db.InboxItems.Where(i => i.TemplateCode != null && i.TemplateCode.StartsWith(CareTemplateCodes.Prefix) && i.CreatedAt < cutoff)
                .OrderBy(i => i.Id).Take(Batch).ToListAsync(ct);
            var mail = await db.EmailOutbox.Where(e => e.TemplateCode != null && e.TemplateCode.StartsWith(CareTemplateCodes.Prefix) && e.CreatedAt < cutoff)
                .OrderBy(e => e.Id).Take(Batch).ToListAsync(ct);
            if (inbox.Count + mail.Count == 0) return total;
            db.InboxItems.RemoveRange(inbox);
            db.EmailOutbox.RemoveRange(mail);
            await db.SaveChangesAsync(ct);
            total += inbox.Count + mail.Count;
        }
    }

    public async Task<int> RedactVeteranPostMail(CancellationToken ct = default)
    {
        var days = Math.Clamp(await settings.Get(VeteranMailSettings.PostMailRetentionDays, VeteranMailSettings.DefaultPostMailRetentionDays, ct), 1, 3650);
        var cutoff = time.GetUtcNow().AddDays(-days);
        const string prefix = "veterans.post:", redacted = "redacted:";
        var total = 0;
        while (true)
        {
            // Надіслані — від надсилання, остаточно не надіслані — від створення; уже стерті пропускаються.
            var mail = await db.EmailOutbox.Where(e => e.DedupeKey.StartsWith(prefix) && !e.ToEmail.StartsWith(redacted)
                                                      && ((e.Status == "sent" && e.SentAt < cutoff) || (e.Status == "failed" && e.CreatedAt < cutoff)))
                .OrderBy(e => e.Id).Take(Batch).ToListAsync(ct);
            if (mail.Count == 0) return total;
            foreach (var m in mail) m.Redact();
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            total += mail.Count;
            if (mail.Count < Batch) return total;
        }
    }
}
