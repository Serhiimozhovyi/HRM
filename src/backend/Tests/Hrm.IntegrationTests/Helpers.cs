using System.Text.Json.Nodes;
using Hrm.Platform.Messaging;

using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Persistence;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Hrm.IntegrationTests;

public sealed record OrgTree(Guid Hq, Guid Sales, Guid East, Guid West, Guid Hr, Guid EastUnit, string Source, Guid WestUnit = default);

public static class Helpers
{
    public static async Task<OrgTree> ImportSample(this HrmFixture fx, ApiClient admin, string tag)
    {
        var source = $"file:test-{tag}";
        var response = await admin.PostFile($"/api/v1/org/import?source={source}", OrgWorkbook.Sample(tag + "-"), "org.xlsx");
        var report = await admin.Read<JsonNode>(response);
        report["errors"]!.AsArray().ShouldBeEmpty();

        var departments = (await admin.Read<JsonNode>(await admin.Get("/api/v1/org/departments"))).AsArray();
        Guid Dept(string name) => departments.First(d => d!["name"]!.GetValue<string>() == $"{name} {tag}-")!["id"]!.GetValue<Guid>();
        var east = Dept("Відділ продажів Схід");
        var units = (await admin.Read<JsonNode>(await admin.Get($"/api/v1/org/staffing-units?departmentId={east}"))).AsArray();
        var unit = units.First(u => u!["positionName"]!.GetValue<string>() == "Менеджер з продажу")!["id"]!.GetValue<Guid>();
        var west = Dept("Відділ продажів Захід");
        var westUnits = (await admin.Read<JsonNode>(await admin.Get($"/api/v1/org/staffing-units?departmentId={west}"))).AsArray();
        var westUnit = westUnits.First(u => u!["positionName"]!.GetValue<string>() == "Менеджер з продажу")!["id"]!.GetValue<Guid>();
        return new OrgTree(Dept("Центральний офіс"), Dept("Комерційний департамент"), east,
            west, Dept("HR-департамент"), unit, source, westUnit);
    }

    public static async Task<int> Dispatch(this HrmFixture fx)
    {
        // Тести ділять одну БД: забираємо пачки, доки черга не спорожніє, а не одну пачку.
        var total = 0;
        for (var i = 0; i < 50; i++)
        {
            await using var scope = fx.Factory.Services.CreateAsyncScope();
            var count = await scope.ServiceProvider.GetRequiredService<OutboxDispatcher>().DispatchBatch(CancellationToken.None);
            total += count;
            if (count < OutboxDispatcher.BatchSize) break;
        }
        return total;
    }

    /// <summary>Скаляр першого рядка від імені власника БД (як DBA): стан таблиць, які закриті від hrm_app.</summary>
    public static async Task<T> Sql<T>(this HrmFixture fx, string sql)
    {
        await using var connection = new NpgsqlConnection(fx.AdminConnectionString);
        await connection.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, connection);
        var value = await cmd.ExecuteScalarAsync();
        if (value is null or DBNull) return default!;
        if (value is T typed) return typed;
        var target = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        return (T)Convert.ChangeType(value, target, System.Globalization.CultureInfo.InvariantCulture);
    }

    public static async Task Exec(this HrmFixture fx, string sql)
    {
        await using var connection = new NpgsqlConnection(fx.AdminConnectionString);
        await connection.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, connection);
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>SQL від імені заданої ролі БД (перевірка прав: permission denied).</summary>
    public static async Task ExecAs(this HrmFixture fx, string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, connection);
        await cmd.ExecuteNonQueryAsync();
    }
}

public static class ProblemExtensions
{
    public static async Task<string?> Code(this HttpResponseMessage response) =>
        JsonNode.Parse(await response.Content.ReadAsStringAsync())?["code"]?.GetValue<string>();
}
