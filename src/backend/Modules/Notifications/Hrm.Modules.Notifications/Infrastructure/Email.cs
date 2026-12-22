using Hrm.Modules.Notifications.Contracts;
using Hrm.Modules.Notifications.Domain;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Hrm.Platform.Security;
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
    public string FromName { get; set; } = "HRM AgriChain";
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

/// <summary>Знеособлений опис помилки відправлення: тип винятку й код SMTP, без тексту повідомлення (там адреси).</summary>
internal static class EmailErrors
{
    public static string Describe(Exception ex) => ex switch
    {
        SmtpCommandException c => $"SMTP відхилив лист: {c.StatusCode} ({c.ErrorCode})",
        SmtpProtocolException => "Помилка протоколу SMTP",
        AuthenticationException => "Помилка автентифікації SMTP",
        MailKit.ServiceNotConnectedException or MailKit.ServiceNotAuthenticatedException => "Немає з'єднання з SMTP",
        System.Net.Sockets.SocketException or IOException => "SMTP недоступний",
        FormatException or ParseException => "Некоректна адреса одержувача",
        _ => $"Помилка відправлення: {ex.GetType().Name}"
    };
}

internal sealed class EmailQueueProcessor(
    NotificationsDbContext db, IEmailTransport transport, IFieldProtector protector, TimeProvider time, ILogger<EmailQueueProcessor> logger)
    : IEmailQueueProcessor
{
    private const int MaxAttempts = 5;
    private const int BatchSize = 50;
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(5);

    public async Task<int> SendPending(CancellationToken ct = default)
    {
        var batch = await Claim(ct);
        var sent = 0;
        foreach (var item in batch)
        {
            try
            {
                // Тіло з секретом розшифровується лише на час відправлення; після MarkSent його в БД немає.
                var body = item.BodyProtected ? protector.Unprotect(item.Body, item.BodyContext) : item.Body;
                await transport.Send(item.ToEmail, item.Subject, body, ct);
                item.MarkSent(time.GetUtcNow());
                sent++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Повідомлення винятку SMTP містить адресу одержувача: у журнал і БД йде лише знеособлений опис.
                var reason = EmailErrors.Describe(ex);
                logger.LogWarning("Не вдалося надіслати лист {EmailId}: {Reason}", item.Id, reason);
                item.MarkFailed(reason, MaxAttempts, time.GetUtcNow());
            }
            await db.SaveChangesAsync(ct);
        }
        return sent;
    }

    /// <summary>FOR UPDATE SKIP LOCKED + оренда: паралельні виклики беруть різні листи; прострочена оренда повертає лист у чергу.</summary>
    private async Task<List<EmailOutboxItem>> Claim(CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = time.GetUtcNow();
        var ids = await db.Database.SqlQuery<Guid>($"""
            select id as "Value" from notify.email_outbox
            where (status = 'pending' and (next_attempt_at is null or next_attempt_at <= {now}))
               or (status = 'sending' and next_attempt_at <= {now})
            order by id
            limit {BatchSize}
            for update skip locked
            """).ToListAsync(ct);
        var batch = await db.EmailOutbox.Where(e => ids.Contains(e.Id)).OrderBy(e => e.Id).ToListAsync(ct);
        foreach (var item in batch) item.Lease(now + Lease);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return batch;
    }
}
