using Hrm.Modules.Access.Domain;
using Hrm.Modules.AiTasks.Domain;
using Hrm.Modules.AiTasks.Infrastructure;
using Hrm.Modules.Files;
using Hrm.Modules.Access.Infrastructure;
using Hrm.Modules.Org.Application;
using Hrm.Modules.Org.Infrastructure;
using Hrm.Modules.Settings.Domain;
using Hrm.Modules.Settings.Infrastructure;
using Hrm.Platform.Messaging;
using Hrm.Platform.Modules;
using Hrm.Platform.Security;
using Hrm.Platform.Web;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Migrator;

/// <summary>Лише Local: вмикає тогли зрізу (крім files.antivirus), імпортує зразок оргструктури й видає ролі тестовим користувачам realm hrm-local. Ідемпотентно.</summary>
internal static class LocalSeeder
{
    private const string SampleSource = "file:org";
    private const string SalesDepartment = "D-SALES";

    private sealed record SeedUser(string Subject, string Name, (string Role, ScopeKind Scope)[] Roles);

    private static readonly SeedUser[] Users =
    [
        new("11111111-1111-4111-8111-111111111111", "Рекрутер Тестовий", [("recruiter", ScopeKind.Subtree)]),
        new("22222222-2222-4222-8222-222222222222", "Керівник Тестовий", [("hiring_manager", ScopeKind.Subtree)]),
        new("33333333-3333-4333-8333-333333333333", "Кадровик Тестовий", [("hr_admin", ScopeKind.All), ("it_admin", ScopeKind.All)]),
        new("44444444-4444-4444-8444-444444444444", "Безпека Тестова", [("security", ScopeKind.All)])
    ];

    public static async Task Run(IServiceProvider services, CancellationToken ct = default)
    {
        await using var scope = services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        await SeedAgent(sp.GetRequiredService<AiDbContext>(), sp.GetRequiredService<IConfiguration>().GetSection("AiTasks:LocalAgent"), sp.GetRequiredService<TimeProvider>(), ct);
        await SeedToggles(sp.GetRequiredService<SettingsDbContext>(), ct);
        await ImportSample(sp, ct);
        var sales = await sp.GetRequiredService<OrgDbContext>().Departments.AsNoTracking()
            .Where(d => d.Source == SampleSource && d.ExtRef == SalesDepartment)
            .Select(d => (Guid?)d.Id).FirstOrDefaultAsync(ct);
        await SeedUsers(sp.GetRequiredService<AccessDbContext>(), sales, ct);
    }

    /// <summary>Підрозділи потрібні для областей ролей, тож зразок оргструктури імпортується до видачі ролей.</summary>
    private static async Task ImportSample(IServiceProvider sp, CancellationToken ct)
    {
        if (await sp.GetRequiredService<OrgDbContext>().Departments.AnyAsync(d => d.Source == SampleSource, ct)) return;
        var path = FindSample();
        if (path is null) return;
        await using var stream = File.OpenRead(path);
        await sp.GetRequiredService<IDispatcher>().Send(new ImportOrgCommand(stream, SampleSource), ct);
    }

    private static string? FindSample()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "deploy", "local", "samples", "org-import.xlsx");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    /// <summary>Агент для ручної перевірки (curl, MCP-клієнт): dev-токен із appsettings.Local.json; усі типи, без вебхука.</summary>
    private static async Task SeedAgent(AiDbContext db, IConfigurationSection config, TimeProvider time, CancellationToken ct)
    {
        var token = config["Token"];
        if (!AgentTokens.LooksLike(token, AgentTokens.AgentPrefix)) return;
        var hash = AgentTokens.Hash(token!);
        if (await db.AgentClients.AnyAsync(c => c.TokenHash == hash, ct)) return;
        db.AgentClients.Add(new AgentClient(config["Name"] ?? "local-fake-agent", hash, AgentTokens.PrefixOf(token!),
            ["recruiting.resume-parse", "recruiting.shortlist", "recruiting.interview-questions"], time.GetUtcNow().AddYears(1), null));
        await db.SaveChangesAsync(ct);
    }

    private static async Task SeedToggles(SettingsDbContext db, CancellationToken ct)
    {
        var rows = await db.FeatureToggles.ToDictionaryAsync(t => t.Key, ct);
        foreach (var f in ModuleCatalog.All.SelectMany(m => m.Features))
        {
            // Антивірус потребує окремого контейнера ClamAV (профіль antivirus): його вмикають свідомо.
            var enable = f.Key != FilesModule.AntivirusFeature.Key;
            if (rows.TryGetValue(f.Key, out var row)) { if (enable) row.SetEnabled(true); }
            else db.FeatureToggles.Add(new FeatureToggle(f.Key, f.Ticket, f.Title, f.Purpose, enable));
        }
        await db.SaveChangesAsync(ct);
    }

    private static async Task SeedUsers(AccessDbContext db, Guid? salesRoot, CancellationToken ct)
    {
        var roles = await db.Roles.AsNoTracking().ToDictionaryAsync(r => r.Code, r => r.Id, ct);
        foreach (var seed in Users)
        {
            var user = await db.Users.FirstOrDefaultAsync(u => u.KeycloakId == seed.Subject, ct);
            if (user is null)
            {
                user = new AccessUser(seed.Subject, seed.Name, null);
                db.Users.Add(user);
                await db.SaveChangesAsync(ct);
            }

            // Без підрозділів зразка область піддерева неможлива: роль не видається (запустіть сід після імпорту).
            var wanted = seed.Roles
                .Where(r => r.Scope != ScopeKind.Subtree || salesRoot is not null)
                .Select(r => (RoleId: roles[r.Role], r.Scope, Root: r.Scope == ScopeKind.Subtree ? salesRoot : null))
                .ToList();
            var existing = await db.RoleAssignments.Where(a => a.UserId == user.Id).ToListAsync(ct);
            db.RoleAssignments.RemoveRange(existing.Where(a => !wanted.Any(w => w.RoleId == a.RoleId && w.Scope == a.Scope && w.Root == a.RootDepartmentId)));
            foreach (var w in wanted.Where(w => !existing.Any(a => a.RoleId == w.RoleId && a.Scope == w.Scope && a.RootDepartmentId == w.Root)))
                db.RoleAssignments.Add(new RoleAssignment(user.Id, w.RoleId, w.Scope, w.Root));
        }
        await db.SaveChangesAsync(ct);
    }
}
