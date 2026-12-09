using Hrm.Modules.Access.Domain;
using Hrm.Modules.Access.Infrastructure;
using Hrm.Modules.Settings.Domain;
using Hrm.Modules.Settings.Infrastructure;
using Hrm.Platform.Modules;
using Hrm.Platform.Security;
using Hrm.Platform.Web;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Migrator;

/// <summary>Лише Local: вмикає тогли зрізу й видає ролі тестовим користувачам realm hrm-local. Ідемпотентно.</summary>
internal static class LocalSeeder
{
    private static readonly (string Subject, string Name, string[] Roles)[] Users =
    [
        ("11111111-1111-4111-8111-111111111111", "Рекрутер Тестовий", ["recruiter"]),
        ("22222222-2222-4222-8222-222222222222", "Керівник Тестовий", ["hiring_manager"]),
        ("33333333-3333-4333-8333-333333333333", "Кадровик Тестовий", ["hr_admin", "it_admin"])
    ];

    public static async Task Run(IServiceProvider services, CancellationToken ct = default)
    {
        await using var scope = services.CreateAsyncScope();
        await SeedToggles(scope.ServiceProvider.GetRequiredService<SettingsDbContext>(), ct);
        await SeedUsers(scope.ServiceProvider.GetRequiredService<AccessDbContext>(), ct);
    }

    private static async Task SeedToggles(SettingsDbContext db, CancellationToken ct)
    {
        var rows = await db.FeatureToggles.ToDictionaryAsync(t => t.Key, ct);
        foreach (var f in ModuleCatalog.All.SelectMany(m => m.Features))
        {
            if (rows.TryGetValue(f.Key, out var row)) row.SetEnabled(true);
            else db.FeatureToggles.Add(new FeatureToggle(f.Key, f.Ticket, f.Title, f.Purpose, true));
        }
        await db.SaveChangesAsync(ct);
    }

    private static async Task SeedUsers(AccessDbContext db, CancellationToken ct)
    {
        var roles = await db.Roles.AsNoTracking().ToDictionaryAsync(r => r.Code, r => r.Id, ct);
        foreach (var (subject, name, roleCodes) in Users)
        {
            var user = await db.Users.FirstOrDefaultAsync(u => u.KeycloakId == subject, ct);
            if (user is null)
            {
                user = new AccessUser(subject, name, null);
                db.Users.Add(user);
                await db.SaveChangesAsync(ct);
            }
            foreach (var code in roleCodes)
            {
                var roleId = roles[code];
                if (!await db.RoleAssignments.AnyAsync(a => a.UserId == user.Id && a.RoleId == roleId, ct))
                    db.RoleAssignments.Add(new RoleAssignment(user.Id, roleId, ScopeKind.All, null));
            }
        }
        await db.SaveChangesAsync(ct);
    }
}
