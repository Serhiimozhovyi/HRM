using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Notifications.Contracts;
using Hrm.Modules.Notifications.Domain;
using Hrm.Modules.Notifications.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Notifications.Application;

/// <summary>Кому в Telegram: обліковий запис, особа Org або обоє (тоді чат, який людина підключила сама, має перевагу).</summary>
internal readonly record struct TelegramRecipient(Guid? UserId, Guid? PersonId);

/// <summary>
/// Ставить нагадування в чергу Telegram (без збереження: зберігає обробник події). Лише шаблони з <see cref="TelegramTemplateCodes"/>; людина без прив'язаного чату,
/// вимкнений обліковий запис чи звільнена особа — нічого.
/// </summary>
internal sealed class TelegramNotifier(NotificationsDbContext db, TelegramChannel channel, IAccessDirectory access, IEmploymentFacts facts, TimeProvider time)
{
    public async Task Stage(TelegramRecipient to, string templateCode, IReadOnlyDictionary<string, string> model, string dedupeKey, DateTimeOffset expiresAt, CancellationToken ct)
    {
        TelegramTemplateCodes.EnsureAllowed(templateCode, model.Keys);
        if (expiresAt <= time.GetUtcNow() || !await channel.IsOn(ct) || await Link(to, ct) is not { } link) return;
        var target = link.Id.ToString("N");
        if (db.TelegramOutbox.Local.Any(m => m.Target == target && m.DedupeKey == dedupeKey)
            || await db.TelegramOutbox.AnyAsync(m => m.Target == target && m.DedupeKey == dedupeKey, ct)) return;
        var template = await db.Templates.AsNoTracking().FirstOrDefaultAsync(t => t.Code == templateCode && t.Channel == Channels.Telegram, ct);
        if (template is null) return;
        db.TelegramOutbox.Add(TelegramOutboxItem.ToChat(link.Id, templateCode, Scribe.Render(template.Body, model), dedupeKey, expiresAt));
    }

    private async Task<TelegramLink?> Link(TelegramRecipient to, CancellationToken ct)
    {
        var person = to.PersonId;
        if (to.UserId is { } user)
        {
            if ((await access.GetActiveUsers([user], ct)).Count == 0) return null;
            if (await db.TelegramLinks.AsNoTracking().FirstOrDefaultAsync(l => l.UserId == user, ct) is { } own) return own;
            person ??= (await access.GetEmployeeIds([user], ct)).TryGetValue(user, out var employee) ? employee : null;
        }
        if (person is not { } p || await db.TelegramLinks.AsNoTracking().FirstOrDefaultAsync(l => l.PersonId == p, ct) is not { } link) return null;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), TelegramTime.Kyiv).DateTime);
        return (await facts.GetPlacements([p], today, ct)).Any(x => x.Active) ? link : null;
    }
}

internal static class TelegramTime
{
    public static readonly TimeZoneInfo Kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    /// <summary>Кінець дня за Києвом.</summary>
    public static DateTimeOffset EndOf(DateOnly day)
    {
        var next = day.AddDays(1).ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(next, Kyiv.GetUtcOffset(next)).ToUniversalTime();
    }
}

internal sealed class TelegramReach(NotificationsDbContext db, TelegramChannel channel) : IMessengerReach
{
    public async Task<IReadOnlySet<Guid>> LinkedPersons(IReadOnlyCollection<Guid>? personIds, CancellationToken ct = default)
    {
        if (personIds is { Count: 0 } || !await channel.IsOn(ct)) return new HashSet<Guid>();
        var q = db.TelegramLinks.AsNoTracking().Where(l => l.PersonId != null);
        if (personIds is not null) q = q.Where(l => personIds.Contains(l.PersonId!.Value));
        return (await q.Select(l => l.PersonId!.Value).ToListAsync(ct)).ToHashSet();
    }
}
