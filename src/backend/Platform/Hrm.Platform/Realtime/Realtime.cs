using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Platform.Realtime;

/// <summary>Повідомлення реального часу користувачу: лише id і стан, дані клієнт бере через REST (SignalR, TDD зрізу 3).</summary>
public sealed record RealtimeMessage(Guid UserId, string Method, object Payload);

public static class RealtimeChannel
{
    public const string Name = "hrm_realtime";
    public static string Group(Guid userId) => $"user:{userId}";
}

public interface IRealtimePublisher
{
    /// <summary>
    /// <c>pg_notify</c> у поточній транзакції <paramref name="db"/>: повідомлення йде лише після коміту. Викликач відкриває
    /// явну транзакцію (BeginTransaction), інакше повідомлення піде одразу.
    /// </summary>
    Task Publish(DbContext db, RealtimeMessage message, CancellationToken ct = default);
}

internal sealed class RealtimePublisher : IRealtimePublisher
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task Publish(DbContext db, RealtimeMessage message, CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(new { user = message.UserId, method = message.Method, args = message.Payload }, Json);
        await db.Database.ExecuteSqlAsync($"select pg_notify({RealtimeChannel.Name}, {body})", ct);
    }
}
