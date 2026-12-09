using Hrm.Modules.Access.Domain;
using Hrm.Modules.AiTasks.Domain;
using Hrm.Modules.AiTasks.Infrastructure;
using Hrm.Modules.Files;
using Hrm.Modules.Access.Infrastructure;
using Hrm.Modules.Org.Application;
using Hrm.Modules.Org.Infrastructure;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Psychology.Domain;
using Hrm.Modules.Psychology.Infrastructure;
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
        new("44444444-4444-4444-8444-444444444444", "Безпека Тестова", [("security", ScopeKind.All)]),
        new(EmployeeSubject, "Працівник Тестовий", [("employee", ScopeKind.Own)])
    ];

    // Вигадані користувачі психологічної підтримки (realm hrm-local); жодного змісту консультацій.
    private const string EmployeeSubject = "77777777-7777-4777-8777-777777777777";
    private const string PsychologistSubject = "55555555-5555-4555-8555-555555555555";
    private const string PsychLeadSubject = "66666666-6666-4666-8666-666666666666";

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
        await SeedPsychology(sp, ct);
    }

    /// <summary>Психолог і головний психолог (роль видає лише Psychology через Access Contracts) і кілька вільних слотів; без клієнтів і змісту.</summary>
    private static async Task SeedPsychology(IServiceProvider sp, CancellationToken ct)
    {
        var db = sp.GetRequiredService<PsychDbContext>();
        var roles = sp.GetRequiredService<IModuleRoleAssignments>();
        var people = new[] { (PsychLeadSubject, "Головний психолог Тестовий", StaffKinds.Lead, "psych_lead"), (PsychologistSubject, "Психолог Тестовий", StaffKinds.Psychologist, "psychologist") };
        Staff? psychologist = null;
        foreach (var (subject, name, kind, role) in people)
        {
            var userId = await roles.EnsureUser(subject, name, ct);
            var staff = await db.Staff.FirstOrDefaultAsync(s => s.UserId == userId, ct);
            if (staff is null)
            {
                staff = new Staff(userId, kind, name, null);
                db.Staff.Add(staff);
                await db.SaveChangesAsync(ct);
            }
            await roles.Set("Psychology", userId, role, true, ct);
            if (kind == StaffKinds.Psychologist) psychologist = staff;
        }
        if (psychologist is null || await db.Slots.AnyAsync(s => s.StaffId == psychologist.Id, ct)) return;
        var kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, kyiv).DateTime).AddDays(2);
        for (var i = 0; i < 5; i++, day = day.AddDays(1))
        {
            if (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) { i--; continue; }
            foreach (var hour in new[] { 10, 11, 14 })
            {
                var start = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(new TimeOnly(hour, 0)), kyiv), TimeSpan.Zero);
                db.Slots.Add(new Slot(psychologist.Id, start, start.AddMinutes(50), Formats.All));
            }
        }
        await db.SaveChangesAsync(ct);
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
