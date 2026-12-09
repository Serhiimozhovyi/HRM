using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hrm.Modules.AiTasks.Contracts;
using Hrm.Modules.AiTasks.Infrastructure;
using Hrm.Platform.Persistence;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.AiTasks.Application;

public static class WebhookSignature
{
    public const string Header = "X-Hrm-Signature";

    /// <summary><c>t=&lt;unix&gt;,v1=&lt;HMAC-SHA256(secret, t + "." + body)&gt;</c>; агент перевіряє підпис і час (±5 хв).</summary>
    public static string Sign(string secret, long unixSeconds, string body)
    {
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{unixSeconds}.{body}"));
        return $"t={unixSeconds},v1={Convert.ToHexStringLower(mac)}";
    }

    public static bool Verify(string secret, string header, string body, DateTimeOffset now, TimeSpan tolerance)
    {
        var parts = header.Split(',').Select(p => p.Split('=', 2)).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1]);
        if (!parts.TryGetValue("t", out var t) || !long.TryParse(t, out var unix) || !parts.TryGetValue("v1", out var v1)) return false;
        if (Math.Abs((now - DateTimeOffset.FromUnixTimeSeconds(unix)).TotalSeconds) > tolerance.TotalSeconds) return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(Sign(secret, unix, body)), Encoding.UTF8.GetBytes($"t={unix},v1={v1}"));
    }
}

/// <summary>Середовища з вигаданими даними (Local, Testing): там дозволено http і локальні адреси (вебхук, замок).</summary>
public static class AiEnvironments
{
    private static readonly string[] Relaxed = ["Local", "Testing"];

    public static bool IsRelaxed(IHostEnvironment env) => IsRelaxed(env.EnvironmentName);

    public static bool IsRelaxed(string environmentName) => Relaxed.Contains(environmentName, StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Захист від SSRF вебхука: поза Local/Testing з'єднання лише з публічними адресами (перевірка IP після розв'язання DNS
/// у <see cref="Connect"/>, тож DNS-rebinding не обходить її); переадресації вимкнено.
/// </summary>
public static class WebhookAddressPolicy
{
    public static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)
            || address.Equals(IPAddress.Broadcast) || address.Equals(IPAddress.IPv6None)) return false;
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
            return !(address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast || address.IsIPv6UniqueLocal);
        var b = address.GetAddressBytes();
        return !(b[0] == 10 || b[0] == 0 || b[0] == 127                  // приватна, «ця мережа», loopback
            || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)                // приватна
            || (b[0] == 192 && b[1] == 168)                             // приватна
            || (b[0] == 169 && b[1] == 254)                             // link-local, метадані хмари
            || (b[0] == 100 && b[1] >= 64 && b[1] <= 127)               // CGNAT
            || b[0] >= 224);                                            // multicast, зарезервовані
    }

    public static SocketsHttpHandler Handler(bool relaxed) => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(5),
        ConnectCallback = relaxed ? null : Connect
    };

    private static async ValueTask<Stream> Connect(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var addresses = IPAddress.TryParse(context.DnsEndPoint.Host, out var literal)
            ? [literal] : await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct);
        var allowed = addresses.Where(IsPublic).ToArray();
        if (allowed.Length == 0 || allowed.Length != addresses.Length)
            throw new HttpRequestException("Адреса вебхука веде в приватну, локальну або службову мережу.");
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(allowed, context.DnsEndPoint.Port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}

/// <summary>
/// Вебхук-підказка (ADR-0007: основний шлях — опитування): тіло без ПД і без токена, підпис HMAC. Лише https поза Local/Testing.
/// Одна доставка — один агент: помилка піднімається, щоб outbox повторив лише її.
/// </summary>
internal sealed class WebhookAgentHook(
    AiDbContext db, IFieldProtector protector, IHttpClientFactory http, IHostEnvironment env, TimeProvider time,
    ILogger<WebhookAgentHook> log) : IAgentHook
{
    public const string ClientName = "ai-webhook";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task Notify(AgentHookMessage message, CancellationToken ct = default)
    {
        var now = time.GetUtcNow();
        var client = await db.AgentClients.AsNoTracking().FirstOrDefaultAsync(c => c.Id == message.ClientId, ct);
        // Агента відкликали, вебхук прибрали чи тип більше не дозволено: доставляти нікому.
        if (client is null || !client.IsActive(now) || client.WebhookUrl is null || !client.AllowedTypes.Contains(message.Type)) return;
        if (!Uri.TryCreate(client.WebhookUrl, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && AiEnvironments.IsRelaxed(env))))
            return;

        var body = JsonSerializer.Serialize(new { @event = "task.available", type = message.Type, taskId = message.TaskId, at = message.At }, Json);
        using var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        if (client.WebhookSecret is { Length: > 0 } secret)
            request.Headers.Add(WebhookSignature.Header,
                WebhookSignature.Sign(protector.Unprotect(secret, client.WebhookContext), now.ToUnixTimeSeconds(), body));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            using var response = await http.CreateClient(ClientName).SendAsync(request, timeout.Token);
            // Переадресацію не виконуємо (3xx — збій): інакше підпис і тіло пішли б на іншу адресу.
            if (!response.IsSuccessStatusCode) throw new HttpRequestException($"Вебхук відповів {(int)response.StatusCode}.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            log.LogWarning("Вебхук агента {ClientId} не доставлено: {Error}", client.Id, ex.GetType().Name);
            throw;
        }
    }
}

/// <summary>
/// Подія <c>ai.task-created</c> → окреме повідомлення outbox на кожного агента з вебхуком (тогл <c>ai.agent-webhook</c>).
/// Inbox пишеться в тій самій транзакції (один SaveChanges), тож повтор події не розмножує доставки.
/// </summary>
internal sealed class AiTaskCreatedHandler(AiDbContext db, IFeatureToggles toggles, TimeProvider time)
    : IIntegrationEventHandler<AiTaskCreated>
{
    public async Task Handle(AiTaskCreated evt, CancellationToken ct)
    {
        if (!await toggles.IsEnabled(AiFeatureKeys.AgentWebhook, ct) || !await toggles.IsEnabled(AiFeatureKeys.Tasks, ct)) return;
        var now = time.GetUtcNow();
        var clients = (await db.AgentClients.AsNoTracking().Where(c => c.RevokedAt == null && c.ExpiresAt > now && c.WebhookUrl != null).ToListAsync(ct))
            .Where(c => c.AllowedTypes.Contains(evt.Type)).ToList();
        if (clients.Count == 0) return;
        foreach (var client in clients) db.Publish(new AgentWebhookDue(evt.TaskId, evt.Type, client.Id), time);
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Доставка одному агенту. Без запису в БД: повтор (outbox) лише будить агента ще раз — ідемпотентно для агента.</summary>
internal sealed class AgentWebhookDueHandler(IFeatureToggles toggles, IAgentHook hook, TimeProvider time)
    : IIntegrationEventHandler<AgentWebhookDue>
{
    public async Task Handle(AgentWebhookDue evt, CancellationToken ct)
    {
        if (!await toggles.IsEnabled(AiFeatureKeys.AgentWebhook, ct) || !await toggles.IsEnabled(AiFeatureKeys.Tasks, ct)) return;
        await hook.Notify(new AgentHookMessage(evt.Type, evt.TaskId, time.GetUtcNow(), evt.ClientId), ct);
    }
}
