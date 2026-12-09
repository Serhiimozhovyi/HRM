using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hrm.Modules.AiTasks.Contracts;
using Hrm.Modules.AiTasks.Infrastructure;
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

/// <summary>
/// Вебхук-підказка (ADR-0007: основний шлях — опитування): тіло без ПД і без токена, підпис HMAC. Лише https поза Local/Test.
/// Збій одного агента не заважає іншим; помилка піднімається наприкінці, щоб outbox повторив доставку.
/// </summary>
internal sealed class WebhookAgentHook(
    AiDbContext db, IFieldProtector protector, IHttpClientFactory http, IHostEnvironment env, TimeProvider time,
    ILogger<WebhookAgentHook> log) : IAgentHook
{
    public const string ClientName = "ai-webhook";
    private static readonly string[] Relaxed = ["Local", "Test", "Testing"];

    public async Task Notify(AgentHookMessage message, CancellationToken ct = default)
    {
        var now = time.GetUtcNow();
        var clients = (await db.AgentClients.AsNoTracking().Where(c => c.RevokedAt == null && c.ExpiresAt > now && c.WebhookUrl != null).ToListAsync(ct))
            .Where(c => c.AllowedTypes.Contains(message.Type)).ToList();
        var failures = new List<Exception>();
        foreach (var client in clients)
        {
            try
            {
                if (!Uri.TryCreate(client.WebhookUrl, UriKind.Absolute, out var uri)
                    || (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && Relaxed.Contains(env.EnvironmentName, StringComparer.OrdinalIgnoreCase))))
                    continue;
                var body = JsonSerializer.Serialize(new { @event = "task.available", type = message.Type, taskId = message.TaskId, at = message.At },
                    new JsonSerializerOptions(JsonSerializerDefaults.Web));
                using var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
                if (client.WebhookSecret is { Length: > 0 } secret)
                    request.Headers.Add(WebhookSignature.Header,
                        WebhookSignature.Sign(protector.Unprotect(secret, client.WebhookContext), now.ToUnixTimeSeconds(), body));
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                using var response = await http.CreateClient(ClientName).SendAsync(request, timeout.Token);
                response.EnsureSuccessStatusCode();
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                log.LogWarning("Вебхук агента {ClientId} не доставлено: {Error}", client.Id, ex.GetType().Name);
                failures.Add(ex);
            }
        }
        if (failures.Count > 0) throw new AggregateException("Вебхук не доставлено частині агентів.", failures);
    }
}

/// <summary>Подія <c>ai.task-created</c> → підказка агентам (тогл <c>ai.agent-webhook</c>). Без запису в БД: ідемпотентна сама.</summary>
internal sealed class AiTaskCreatedHandler(IFeatureToggles toggles, IAgentHook hook, TimeProvider time)
    : IIntegrationEventHandler<AiTaskCreated>
{
    public async Task Handle(AiTaskCreated evt, CancellationToken ct)
    {
        if (!await toggles.IsEnabled(AiFeatureKeys.AgentWebhook, ct) || !await toggles.IsEnabled(AiFeatureKeys.Tasks, ct)) return;
        await hook.Notify(new AgentHookMessage(evt.Type, evt.TaskId, time.GetUtcNow()), ct);
    }
}
