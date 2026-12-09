using System.Text.Json;
using Hrm.Platform.Persistence;
using Hrm.Platform.Realtime;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Hrm.Platform.Web;

/// <summary>Хаб /hubs/app: клієнт лише слухає; повідомлення (id і стан) надходять з Postgres LISTEN/NOTIFY.</summary>
[Authorize]
public sealed class HrmHub(IAccessResolver resolver) : Hub
{
    // Хаб живе в окремому DI-scope, тож користувача беремо з Context.User, а не з ICurrentUser запиту.
    public override async Task OnConnectedAsync()
    {
        var subject = WebSetup.SubjectOf(Context.User);
        if (subject is null)
        {
            Context.Abort();
            return;
        }
        var (name, email) = WebSetup.ProfileOf(Context.User!, subject);
        var access = await resolver.Resolve(subject, name, email, Context.ConnectionAborted);
        await Groups.AddToGroupAsync(Context.ConnectionId, RealtimeChannel.Group(access.UserId));
        await base.OnConnectedAsync();
    }
}

/// <summary>Слухає канал hrm_realtime і розсилає повідомлення в групу користувача (кожен інстанс веб-хоста).</summary>
internal sealed class RealtimeListener(IConfiguration configuration, IHubContext<HrmHub> hub, ILogger<RealtimeListener> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var cs = configuration.GetConnectionString(DbRegistration.ConnectionStringName);
        if (string.IsNullOrEmpty(cs)) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await Listen(cs, stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception e)
            {
                log.LogWarning(e, "Слухач реального часу втратив з'єднання, повтор через 5 с");
                try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    private async Task Listen(string connectionString, CancellationToken ct)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString) { KeepAlive = 30, Pooling = false };
        await using var conn = new NpgsqlConnection(builder.ConnectionString);
        await conn.OpenAsync(ct);
        conn.Notification += (_, e) => _ = Dispatch(e.Payload);
        await using (var cmd = new NpgsqlCommand($"listen {RealtimeChannel.Name}", conn)) await cmd.ExecuteNonQueryAsync(ct);
        while (!ct.IsCancellationRequested) await conn.WaitAsync(ct);
    }

    private async Task Dispatch(string payload)
    {
        try
        {
            if (RealtimeEnvelope.Parse(payload) is not { } message)
            {
                log.LogWarning("Відкинуто повідомлення реального часу невідомого вигляду");
                return;
            }
            await hub.Clients.Group(RealtimeChannel.Group(message.User)).SendAsync(message.Method, message.Args);
        }
        catch (Exception e)
        {
            log.LogWarning(e, "Не вдалося розіслати повідомлення реального часу");
        }
    }
}

/// <summary>
/// Розбір повідомлення з каналу <c>hrm_realtime</c>. NOTIFY може надіслати будь-яка роль БД (і hrm_public), тож клієнту йдуть
/// лише відомі методи з аргументами відомого вигляду, зібрані заново (сирий JSON не пересилається).
/// </summary>
public static class RealtimeEnvelope
{
    public sealed record Message(Guid User, string Method, object Args);

    public static Message? Parse(string payload)
    {
        try
        {
            using var doc = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 4 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("user", out var u) || !u.TryGetGuid(out var user)
                || !root.TryGetProperty("method", out var m) || m.ValueKind != JsonValueKind.String) return null;
            var args = root.TryGetProperty("args", out var a) ? a : default;
            object? safe = m.GetString() switch
            {
                "inboxChanged" when args.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
                    || (args.ValueKind == JsonValueKind.Object && !args.EnumerateObject().Any()) => new { },
                "aiTaskUpdated" when args.ValueKind == JsonValueKind.Object => AiTaskUpdated(args),
                _ => null
            };
            return safe is null ? null : new Message(user, m.GetString()!, safe);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static readonly HashSet<string> AiTaskKeys = ["taskId", "type", "status", "subjectType", "subjectId"];

    private static object? AiTaskUpdated(JsonElement args)
    {
        if (args.EnumerateObject().Any(p => !AiTaskKeys.Contains(p.Name))) return null;
        if (!Guid(args, "taskId", out var taskId) || !Guid(args, "subjectId", out var subjectId)
            || !Code(args, "type", 100, out var type) || !Code(args, "status", 16, out var status) || !Code(args, "subjectType", 50, out var subjectType))
            return null;
        return new { taskId, type, status, subjectType, subjectId };
    }

    private static bool Guid(JsonElement o, string name, out Guid value)
    {
        value = default;
        return o.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String && p.TryGetGuid(out value);
    }

    /// <summary>Коди (тип задачі, стан, предмет): латиниця, цифри, «.», «_», «-».</summary>
    private static bool Code(JsonElement o, string name, int max, out string value)
    {
        value = "";
        if (!o.TryGetProperty(name, out var p) || p.ValueKind != JsonValueKind.String) return false;
        value = p.GetString() ?? "";
        return value.Length is > 0 and <= 100 && value.Length <= max && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');
    }
}

/// <summary>
/// Підключення до хабу лише з дозволеного походження (cookie SameSite=Strict + перевірка Origin). Дозволені — з налаштування
/// <c>Realtime:AllowedOrigins</c> (зовнішня адреса Hrm.Web, напр. <c>https://hrm.example.com</c>); без нього Host запиту
/// приймається лише в Local/Testing/Development, інакше — 403 (за проксі Host може бути підставним).
/// </summary>
internal sealed class HubOriginMiddleware(RequestDelegate next, IConfiguration configuration, IHostEnvironment env)
{
    private readonly HashSet<string> _allowed = (configuration.GetSection("Realtime:AllowedOrigins").Get<string[]>() ?? [])
        .Select(o => Uri.TryCreate(o, UriKind.Absolute, out var u) ? u.GetLeftPart(UriPartial.Authority) : null)
        .OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);

    private readonly bool _hostFallback = env.IsEnvironment("Local") || env.IsEnvironment("Testing") || env.IsDevelopment();

    public async Task InvokeAsync(HttpContext ctx)
    {
        if (ctx.Request.Path.StartsWithSegments("/hubs")
            && ctx.Request.Headers.Origin.ToString() is { Length: > 0 } origin && !Allowed(ctx, origin))
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        await next(ctx);
    }

    private bool Allowed(HttpContext ctx, string origin)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)) return false;
        if (_allowed.Count > 0) return _allowed.Contains(uri.GetLeftPart(UriPartial.Authority));
        return _hostFallback && uri.Authority.Equals(ctx.Request.Host.Value, StringComparison.OrdinalIgnoreCase);
    }
}
