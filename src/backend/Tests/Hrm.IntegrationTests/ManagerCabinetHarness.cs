using System.Text.Json.Nodes;
using Hrm.Modules.Org.Domain;
using Hrm.Modules.Org.Infrastructure;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>Вигадана оргструктура напряму в БД Org: дати, ставки, FTE й переведення, яких не задати файлом імпорту. Лише вигадані дані.</summary>
internal sealed class OrgData : IAsyncDisposable
{
    private readonly AsyncServiceScope _scope;
    private readonly OrgDbContext _db;
    private readonly string _source = $"test-cab-{Guid.NewGuid():N}";
    private Enterprise _enterprise = null!;
    private int _seq;

    private OrgData(AsyncServiceScope scope)
    {
        _scope = scope;
        _db = scope.ServiceProvider.GetRequiredService<OrgDbContext>();
    }

    public static async Task<OrgData> Create(HrmFixture fx)
    {
        var data = new OrgData(fx.Factory.Services.CreateAsyncScope());
        data._enterprise = new Enterprise(data._source, "E", "ТОВ «Демо Кластер»");
        data._db.Enterprises.Add(data._enterprise);
        await data._db.SaveChangesAsync();
        return data;
    }

    public async Task<Department> Dept(string name, Department? parent = null)
    {
        var d = new Department(_source, $"D{++_seq}", _enterprise.Id, name);
        d.Update(_enterprise.Id, name, parent?.Id);
        d.SetPath(Department.BuildPath(parent?.Path ?? "/", d.Id));
        _db.Departments.Add(d);
        await _db.SaveChangesAsync();
        return d;
    }

    public async Task<Position> Position(string name)
    {
        var p = new Position(_source, $"P{++_seq}", name, null);
        _db.Positions.Add(p);
        await _db.SaveChangesAsync();
        return p;
    }

    public async Task<StaffingUnit> Unit(Department d, Position p, decimal rate, decimal? salary = null)
    {
        var u = new StaffingUnit(_source, $"U{++_seq}", d.Id, p.Id, rate, salary);
        _db.StaffingUnits.Add(u);
        await _db.SaveChangesAsync();
        return u;
    }

    public async Task<Person> Person(string last, string first, string? email = null, string? taxId = null)
    {
        var p = new Person(_source, $"H{++_seq}", last, first, null, email, taxId);
        _db.People.Add(p);
        await _db.SaveChangesAsync();
        return p;
    }

    public string Source => _source;

    public Task<Employment> Employ(Person person, StaffingUnit unit, DateOnly start, DateOnly? end = null, decimal fte = 1m, decimal? salary = null) =>
        Employ(person, unit.Id, start, end, fte, salary);

    /// <summary>Працевлаштування на наявну штатну одиницю (наприклад, з імпортованого зразка).</summary>
    public async Task<Employment> Employ(Person person, Guid staffingUnitId, DateOnly start, DateOnly? end = null, decimal fte = 1m, decimal? salary = null)
    {
        var e = new Employment(_source, $"M{++_seq}", person.Id, staffingUnitId, fte, start, end, salary);
        _db.Employments.Add(e);
        await _db.SaveChangesAsync();
        return e;
    }

    public ValueTask DisposeAsync() => _scope.DisposeAsync();
}

internal static class CabinetExtensions
{
    public static DateOnly Today() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);

    public static DateOnly Ago(int days) => Today().AddDays(-days);

    /// <summary>Роль із вибраними дозволами (як створив би адміністратор): для перевірки перетину областей.</summary>
    public static async Task<string> CreateRole(this HrmFixture fx, params string[] permissions)
    {
        var code = $"zz-cab-{Guid.NewGuid():N}"[..16];
        await fx.Exec($"insert into access.role (id, code, name, is_system, created_at) values (gen_random_uuid(), '{code}', 'Тестова роль {code}', false, now())");
        foreach (var permission in permissions)
            await fx.Exec($"insert into access.role_permission (role_id, permission_code) select id, '{permission}' from access.role where code = '{code}'");
        return code;
    }

    public static async Task<TestUser> UserWithRole(this HrmFixture fx, string role, ScopeKind scope, Guid? root, string? name = null) =>
        await fx.CreateUser(role, scope, root, name);

    public static async Task<JsonNode> GetJson(this ApiClient client, string url) => await client.Read<JsonNode>(await client.Get(url));
}
