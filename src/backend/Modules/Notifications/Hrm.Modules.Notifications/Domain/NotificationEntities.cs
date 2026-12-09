using Hrm.Platform.Domain;

namespace Hrm.Modules.Notifications.Domain;

public static class Channels
{
    public const string InApp = "inapp";
    public const string Email = "email";
}

public sealed class Template : Entity
{
    public string Code { get; private set; } = "";
    public string Channel { get; private set; } = "";
    public string Subject { get; private set; } = "";
    public string Body { get; private set; } = "";

    private Template() { }
}

public sealed class InboxItem : Entity
{
    public Guid UserId { get; private set; }
    public string Title { get; private set; } = "";
    public string Body { get; private set; } = "";
    public string? Link { get; private set; }
    public DateTimeOffset? ReadAt { get; private set; }

    /// <summary>Захист від дублів: одна подія — одне повідомлення користувачу.</summary>
    public string DedupeKey { get; private set; } = "";

    private InboxItem() { }

    public InboxItem(Guid userId, string title, string body, string? link, string dedupeKey)
    {
        UserId = userId;
        Title = title;
        Body = body;
        Link = link;
        DedupeKey = dedupeKey;
    }

    public void MarkRead(DateTimeOffset now) => ReadAt ??= now;
}

public sealed class EmailOutboxItem : Entity
{
    public Guid? UserId { get; private set; }
    public string ToEmail { get; private set; } = "";
    public string Subject { get; private set; } = "";
    public string Body { get; private set; } = "";
    public string Status { get; private set; } = "pending";
    public int Attempts { get; private set; }
    public string? LastError { get; private set; }
    public DateTimeOffset? SentAt { get; private set; }
    public string DedupeKey { get; private set; } = "";

    private EmailOutboxItem() { }

    public EmailOutboxItem(Guid? userId, string toEmail, string subject, string body, string dedupeKey)
    {
        UserId = userId;
        ToEmail = toEmail;
        Subject = subject;
        Body = body;
        DedupeKey = dedupeKey;
    }

    public void MarkSent(DateTimeOffset now)
    {
        Status = "sent";
        SentAt = now;
        LastError = null;
    }

    public void MarkFailed(string error, int maxAttempts)
    {
        Attempts++;
        LastError = error.Length > 1000 ? error[..1000] : error;
        if (Attempts >= maxAttempts) Status = "failed";
    }
}
