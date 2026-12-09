using Hrm.Modules.Notifications.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Notifications.Application;

public sealed record NotificationDto(Guid Id, string Title, string Body, string? Link, bool Read, DateTimeOffset CreatedAt);

public sealed record NotificationsDto(int Unread, IReadOnlyList<NotificationDto> Items);

public sealed record ListNotificationsQuery : IQuery<NotificationsDto>;

internal sealed class ListNotificationsHandler(NotificationsDbContext db, ICurrentUser user)
    : IQueryHandler<ListNotificationsQuery, NotificationsDto>
{
    public async Task<NotificationsDto> Handle(ListNotificationsQuery query, CancellationToken ct)
    {
        var mine = db.InboxItems.AsNoTracking().Where(i => i.UserId == user.UserId);
        var unread = await mine.CountAsync(i => i.ReadAt == null, ct);
        var items = await mine.OrderByDescending(i => i.Id).Take(50).ToListAsync(ct);
        return new NotificationsDto(unread,
            items.Select(i => new NotificationDto(i.Id, i.Title, i.Body, i.Link, i.ReadAt is not null, i.CreatedAt)).ToList());
    }
}

public sealed record MarkReadCommand(Guid Id) : ICommand<bool>;

internal sealed class MarkReadHandler(NotificationsDbContext db, ICurrentUser user, TimeProvider time)
    : ICommandHandler<MarkReadCommand, bool>
{
    public async Task<bool> Handle(MarkReadCommand command, CancellationToken ct)
    {
        var item = await db.InboxItems.FirstOrDefaultAsync(i => i.Id == command.Id && i.UserId == user.UserId, ct)
            ?? throw new NotFoundException("notification_not_found", "Повідомлення не знайдено.");
        item.MarkRead(time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return true;
    }
}
