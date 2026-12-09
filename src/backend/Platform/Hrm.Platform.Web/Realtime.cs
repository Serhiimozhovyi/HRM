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
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            var user = root.GetProperty("user").GetGuid();
            var method = root.GetProperty("method").GetString()!;
            var args = root.TryGetProperty("args", out var a) ? a.Clone() : default;
            await hub.Clients.Group(RealtimeChannel.Group(user)).SendAsync(method, args);
        }
        catch (Exception e)
        {
            log.LogWarning(e, "Не вдалося розіслати повідомлення реального часу");
        }
    }
}

/// <summary>Підключення до хабу лише з того ж походження (cookie SameSite=Strict + перевірка Origin).</summary>
internal sealed class HubOriginMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext ctx)
    {
        if (ctx.Request.Path.StartsWithSegments("/hubs")
            && ctx.Request.Headers.Origin.ToString() is { Length: > 0 } origin
            && (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) || !uri.Authority.Equals(ctx.Request.Host.Value, StringComparison.OrdinalIgnoreCase)))
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        await next(ctx);
    }
}
