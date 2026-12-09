using Hrm.Modules.Notifications.Contracts;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;

namespace Hrm.Modules.Notifications.Infrastructure;

public sealed class SmtpOptions
{
    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 1025;
    public bool UseSsl { get; set; }
    public string? User { get; set; }
    public string? Password { get; set; }
    public string From { get; set; } = "talent-os@localhost";
    public string FromName { get; set; } = "Talent OS";
}

public interface IEmailTransport
{
    Task Send(string to, string subject, string body, CancellationToken ct);
}

internal sealed class SmtpEmailTransport(IOptions<SmtpOptions> options) : IEmailTransport
{
    public async Task Send(string to, string subject, string body, CancellationToken ct)
    {
        var o = options.Value;
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(o.FromName, o.From));
        message.To.Add(MailboxAddress.Parse(to));
        message.Subject = subject;
        message.Body = new TextPart("plain") { Text = body };

        using var client = new SmtpClient();
        await client.ConnectAsync(o.Host, o.Port, o.UseSsl ? SecureSocketOptions.StartTls : SecureSocketOptions.None, ct);
        if (!string.IsNullOrEmpty(o.User)) await client.AuthenticateAsync(o.User, o.Password ?? "", ct);
        await client.SendAsync(message, ct);
        await client.DisconnectAsync(true, ct);
    }
}

internal sealed class EmailQueueProcessor(
    NotificationsDbContext db, IEmailTransport transport, TimeProvider time, ILogger<EmailQueueProcessor> logger)
    : IEmailQueueProcessor
{
    private const int MaxAttempts = 5;
    private const int BatchSize = 50;

    public async Task<int> SendPending(CancellationToken ct = default)
    {
        var batch = await db.EmailOutbox.Where(e => e.Status == "pending").OrderBy(e => e.Id).Take(BatchSize).ToListAsync(ct);
        var sent = 0;
        foreach (var item in batch)
        {
            try
            {
                await transport.Send(item.ToEmail, item.Subject, item.Body, ct);
                item.MarkSent(time.GetUtcNow());
                sent++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Не вдалося надіслати лист {EmailId}", item.Id);
                item.MarkFailed(ex.Message, MaxAttempts);
            }
            await db.SaveChangesAsync(ct);
        }
        return sent;
    }
}
