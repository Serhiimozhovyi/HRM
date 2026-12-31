using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Access.Domain;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Persistence;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Access.Infrastructure;

internal sealed class AccessResolver(AccessDbContext db, TimeProvider time, ICorrelation correlation, EmployeeRoleGrant employeeRole) : IAccessResolver
{
    public async Task<UserAccess> Provision(string subject, string name, string? email, bool emailVerified, CancellationToken ct)
    {
        var user = await FindOrCreate(subject, name, email, ct);
        if (user.Name != name || user.Email != email)
        {
            user.UpdateProfile(name, email);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException)
            {
                // Паралельний вхід того самого користувача вже оновив профіль: читаємо актуальний запис.
                db.ChangeTracker.Clear();
                user = await FindOrCreate(subject, name, email, ct);
            }
        }
        if (emailVerified && email is not null) await employeeRole.TryGrant(user, email, ct);
        return await Load(user, subject, ct);
    }

    public async Task<bool> IsActive(string subject, CancellationToken ct) =>
        await db.Users.AsNoTracking().AnyAsync(u => u.KeycloakId == subject && u.IsActive, ct);

    public async Task<UserAccess> Resolve(string subject, string name, string? email, CancellationToken ct) =>
        await Load(await FindOrCreate(subject, name, email, ct), subject, ct);

    /// <summary>Читає користувача; якщо немає, вставляє з ON CONFLICT DO NOTHING (гонка першого входу) і читає знову.</summary>
    private async Task<AccessUser> FindOrCreate(string subject, string name, string? email, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.KeycloakId == subject, ct);
        if (user is not null) return user;

        var id = Guid.CreateVersion7();
        var now = time.GetUtcNow();
        var inserted = await db.Database.ExecuteSqlAsync($"""
            insert into access."user" (id, keycloak_id, name, email, is_active, created_at)
            values ({id}, {subject}, {name}, {email}, true, {now})
            on conflict (keycloak_id) do nothing
            """, ct);
        if (inserted == 1)
        {
            db.AuditEntries.Add(new AuditEntry
            {
                Module = db.Schema, EntityType = nameof(AccessUser), EntityId = id, Action = "create",
                Changes = """{"keycloakId":{"masked":true},"name":{"masked":true},"email":{"masked":true}}""",
                UserId = "system", OccurredAt = now, CorrelationId = correlation.Id
            });
            await db.SaveChangesAsync(ct);
        }
        return await db.Users.FirstAsync(u => u.KeycloakId == subject, ct);
    }

    private async Task<UserAccess> Load(AccessUser user, string subject, CancellationToken ct)
    {
        var assignments = await db.RoleAssignments.AsNoTracking()
            .Where(a => a.UserId == user.Id && user.IsActive)
            .Join(db.Roles, a => a.RoleId, r => r.Id, (a, r) => new { a.RoleId, r.Code, a.Scope, a.RootDepartmentId })
            .ToListAsync(ct);
        var roleIds = assignments.Select(a => a.RoleId).Distinct().ToList();
        var permissions = (await db.RolePermissions.AsNoTracking()
                .Where(p => roleIds.Contains(p.RoleId))
                .Select(p => new { p.RoleId, p.PermissionCode })
                .ToListAsync(ct))
            .GroupBy(p => p.RoleId)
            .ToDictionary(g => g.Key, g => (IReadOnlySet<string>)g.Select(p => p.PermissionCode).ToHashSet());

        var grants = assignments
            .Select(a => new RoleGrant(a.Code, permissions.GetValueOrDefault(a.RoleId) ?? new HashSet<string>(), a.Scope, a.RootDepartmentId))
            .ToList();
        return new UserAccess(user.Id, subject, user.Name, user.Email, user.EmployeeId, grants);
    }
}

/// <summary>
/// Роль «працівник» (область «власні») під час входу тому, кого HRM уже знає (Q-402, рішення Сергія 2026-12-31): за підтвердженим email — особа з
/// чинним чи майбутнім місцем роботи в Org або чинна справа новачка. Незнайомий, звільнений чи вимкнений користувач ролі не отримує.
/// </summary>
internal sealed class EmployeeRoleGrant(
    AccessDbContext db, IEmployeeDirectory employees, IEmploymentFacts facts, IEnumerable<INewcomerSource> newcomers, TimeProvider time)
{
    private const string EmployeeRole = "employee";
    private static readonly TimeZoneInfo Kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    public async Task TryGrant(AccessUser user, string email, CancellationToken ct)
    {
        if (!user.IsActive || user.EmployeeRoleGrantedAt is not null || !await IsKnown(email, ct)) return;
        var roleId = await db.Roles.Where(r => r.Code == EmployeeRole).Select(r => r.Id).FirstAsync(ct);
        if (!await db.RoleAssignments.AnyAsync(a => a.UserId == user.Id && a.RoleId == roleId, ct))
            db.RoleAssignments.Add(new RoleAssignment(user.Id, roleId, ScopeKind.Own, null));
        user.MarkEmployeeRoleGranted(time.GetUtcNow());
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            // Паралельний вхід уже видав роль.
            db.ChangeTracker.Clear();
        }
    }

    private async Task<bool> IsKnown(string email, CancellationToken ct)
    {
        var persons = (await employees.FindPersonsByEmail([email], ct)).Select(p => p.PersonId).ToList();
        if (persons.Count > 0 && (await facts.GetHeldPositions(persons, DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), Kyiv).DateTime), true, ct)).Count > 0) return true;
        foreach (var source in newcomers)
            if (await source.HasActiveCase(email, ct)) return true;
        return false;
    }
}

internal sealed class DataScope(ICurrentUser user, IOrgDirectory org) : IDataScope
{
    public Task<DepartmentScope> DepartmentIds(string permission, CancellationToken ct = default) =>
        ScopeResolver.Resolve(user.Grants, permission, (id, c) => org.GetSubtree(id, c),
            (id, c) => org.GetEnterpriseDepartments(id, c), ct);
}

internal sealed class AccessDirectory(AccessDbContext db, IOrgDirectory org, IEmployeeDirectory employees) : IAccessDirectory
{
    public async Task<IReadOnlyDictionary<Guid, Guid>> GetEmployeeIds(IReadOnlyCollection<Guid> userIds, CancellationToken ct = default)
    {
        var ids = userIds.Distinct().ToList();
        return await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id) && u.EmployeeId != null).ToDictionaryAsync(u => u.Id, u => u.EmployeeId!.Value, ct);
    }

    public async Task<IReadOnlyList<UserRef>> GetUsers(IReadOnlyCollection<Guid> userIds, CancellationToken ct = default) =>
        userIds.Count == 0
            ? []
            : await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
                .Select(u => new UserRef(u.Id, u.Name, u.Email)).ToListAsync(ct);

    public async Task<IReadOnlyList<UserRef>> GetActiveUsers(IReadOnlyCollection<Guid> userIds, CancellationToken ct = default) =>
        userIds.Count == 0
            ? []
            : await db.Users.AsNoTracking().Where(u => u.IsActive && userIds.Contains(u.Id))
                .Select(u => new UserRef(u.Id, u.Name, u.Email)).ToListAsync(ct);

    public async Task<DateTimeOffset?> GetCreatedAt(Guid userId, CancellationToken ct = default) =>
        await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => (DateTimeOffset?)u.CreatedAt).FirstOrDefaultAsync(ct);

    public async Task<Guid?> FindUserByEmployee(Guid employeeId, CancellationToken ct = default) =>
        await db.Users.AsNoTracking().Where(u => u.EmployeeId == employeeId).OrderBy(u => u.CreatedAt).Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<UserRef>> SearchUsers(string query, int take, CancellationToken ct = default)
    {
        var q = query.Trim().ToLowerInvariant();
        if (q.Length < 2) return [];
        return await db.Users.AsNoTracking()
            .Where(u => u.IsActive && (u.Name.ToLower().Contains(q) || (u.Email != null && u.Email.ToLower().Contains(q))))
            .OrderBy(u => u.Name).Take(Math.Clamp(take, 1, 50))
            .Select(u => new UserRef(u.Id, u.Name, u.Email)).ToListAsync(ct);
    }

    public Task<IReadOnlyDictionary<Guid, Guid>> FindUsersByEmployees(IReadOnlyCollection<Guid> employeeIds, CancellationToken ct = default) =>
        ByEmployees(db.Users.AsNoTracking(), employeeIds, ct);

    public Task<IReadOnlyDictionary<Guid, Guid>> FindActiveUsersByEmployees(IReadOnlyCollection<Guid> employeeIds, CancellationToken ct = default) =>
        ByEmployees(db.Users.AsNoTracking().Where(u => u.IsActive), employeeIds, ct);

    private static async Task<IReadOnlyDictionary<Guid, Guid>> ByEmployees(IQueryable<AccessUser> users, IReadOnlyCollection<Guid> employeeIds, CancellationToken ct)
    {
        var result = new Dictionary<Guid, Guid>();
        foreach (var chunk in employeeIds.Distinct().Chunk(1000))
        {
            var rows = await users.Where(u => u.EmployeeId != null && chunk.Contains(u.EmployeeId.Value))
                .Select(u => new { EmployeeId = u.EmployeeId!.Value, u.Id, u.CreatedAt }).ToListAsync(ct);
            foreach (var g in rows.GroupBy(r => r.EmployeeId)) result[g.Key] = g.OrderBy(r => r.CreatedAt).First().Id;
        }
        return result;
    }

    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<UserRef>>> FindUsersByPermission(string permission, IReadOnlyCollection<Guid> departmentIds, CancellationToken ct = default)
    {
        var result = new Dictionary<Guid, IReadOnlyList<UserRef>>();
        if (departmentIds.Count == 0) return result;
        var rows = await PermissionHolders(permission, ct);
        foreach (var d in departmentIds.Distinct()) result[d] = await InScope(rows, d, ct);
        return result;
    }

    private sealed record Holder(ScopeKind Scope, Guid? RootDepartmentId, Guid Id, string Name, string? Email);

    private Task<List<Holder>> PermissionHolders(string permission, CancellationToken ct) =>
        db.RoleAssignments.AsNoTracking()
            .Join(db.RolePermissions.Where(p => p.PermissionCode == permission), a => a.RoleId, p => p.RoleId, (a, _) => a)
            .Join(db.Users.Where(u => u.IsActive), a => a.UserId, u => u.Id, (a, u) => new Holder(a.Scope, a.RootDepartmentId, u.Id, u.Name, u.Email))
            .ToListAsync(ct);

    private async Task<IReadOnlyList<UserRef>> InScope(List<Holder> rows, Guid departmentId, CancellationToken ct)
    {
        var ancestors = (await org.GetAncestors(departmentId, ct)).ToHashSet();
        var enterprise = (await org.GetEnterpriseDepartments(departmentId, ct)).ToHashSet();
        return rows
            .Where(r => r.Scope switch
            {
                ScopeKind.All => true,
                ScopeKind.Subtree => r.RootDepartmentId is { } root && ancestors.Contains(root),
                ScopeKind.Enterprise => r.RootDepartmentId is { } root && enterprise.Contains(root),
                _ => false
            })
            .Select(r => new UserRef(r.Id, r.Name, r.Email))
            .DistinctBy(u => u.UserId)
            .ToList();
    }

    public async Task<IReadOnlyList<UserRef>> FindUsersByPermission(string permission, Guid departmentId, CancellationToken ct = default) =>
        await InScope(await PermissionHolders(permission, ct), departmentId, ct);

    public async Task<IReadOnlyList<UserRef>> FindUsersByPermissionInAllScope(string permission, CancellationToken ct = default) =>
        (await db.RoleAssignments.AsNoTracking()
            .Where(a => a.Scope == ScopeKind.All)
            .Join(db.RolePermissions.Where(p => p.PermissionCode == permission), a => a.RoleId, p => p.RoleId, (a, _) => a)
            .Join(db.Users.Where(u => u.IsActive), a => a.UserId, u => u.Id, (_, u) => new UserRef(u.Id, u.Name, u.Email))
            .ToListAsync(ct))
        .DistinctBy(u => u.UserId).ToList();

    public async Task<IReadOnlyList<UserRef>> FindUsersByPermissionForEnterprise(string permission, Guid enterpriseId, CancellationToken ct = default)
    {
        var rows = await PermissionHolders(permission, ct);
        if (rows.Count == 0) return [];
        var departments = (await employees.ListEnterprises(ct)).FirstOrDefault(e => e.Id == enterpriseId)?.DepartmentIds.ToHashSet() ?? [];
        return rows
            .Where(r => r.Scope == ScopeKind.All || (r.Scope == ScopeKind.Enterprise && r.RootDepartmentId is { } root && departments.Contains(root)))
            .Select(r => new UserRef(r.Id, r.Name, r.Email))
            .DistinctBy(u => u.UserId)
            .ToList();
    }

    public async Task<IReadOnlyList<UserRef>> FindUsersWithPermission(string permission, CancellationToken ct = default) =>
        (await db.RoleAssignments.AsNoTracking()
            .Join(db.RolePermissions.Where(p => p.PermissionCode == permission), a => a.RoleId, p => p.RoleId, (a, _) => a)
            .Join(db.Users.Where(u => u.IsActive), a => a.UserId, u => u.Id, (_, u) => new UserRef(u.Id, u.Name, u.Email))
            .ToListAsync(ct))
        .DistinctBy(u => u.UserId).ToList();

    public async Task<IReadOnlyList<UserRef>> FindUsersByRole(string roleCode, Guid departmentId, CancellationToken ct = default)
    {
        var ancestors = (await org.GetAncestors(departmentId, ct)).ToHashSet();
        var enterprise = (await org.GetEnterpriseDepartments(departmentId, ct)).ToHashSet();

        var rows = await db.RoleAssignments.AsNoTracking()
            .Join(db.Roles.Where(r => r.Code == roleCode), a => a.RoleId, r => r.Id, (a, _) => a)
            .Join(db.Users.Where(u => u.IsActive), a => a.UserId, u => u.Id, (a, u) => new { a.Scope, a.RootDepartmentId, u.Id, u.Name, u.Email })
            .ToListAsync(ct);

        return rows
            .Where(r => r.Scope switch
            {
                ScopeKind.All => true,
                ScopeKind.Subtree => r.RootDepartmentId is { } root && ancestors.Contains(root),
                ScopeKind.Enterprise => r.RootDepartmentId is { } root && enterprise.Contains(root),
                _ => false
            })
            .Select(r => new UserRef(r.Id, r.Name, r.Email))
            .DistinctBy(u => u.UserId)
            .ToList();
    }
}

internal sealed class ModuleRoleAssignments(AccessDbContext db, IAccessResolver resolver) : IModuleRoleAssignments
{
    public async Task Set(string module, Guid userId, string roleCode, bool on, CancellationToken ct = default)
    {
        var role = await db.Roles.AsNoTracking().FirstOrDefaultAsync(r => r.Code == roleCode, ct)
            ?? throw new InvalidOperationException($"Роль «{roleCode}» не знайдено.");
        if (!string.Equals(role.ManagedBy, module, StringComparison.Ordinal))
            throw new InvalidOperationException($"Роль «{roleCode}» не закріплена за модулем {module}.");
        if (!await db.Users.AnyAsync(u => u.Id == userId, ct))
            throw new InvalidOperationException("Користувача не знайдено.");

        var existing = await db.RoleAssignments.Where(a => a.UserId == userId && a.RoleId == role.Id).ToListAsync(ct);
        if (on)
        {
            if (existing.Count == 0) db.RoleAssignments.Add(new RoleAssignment(userId, role.Id, ScopeKind.Own, null));
        }
        else db.RoleAssignments.RemoveRange(existing);
        await db.SaveChangesAsync(ct);
    }

    public async Task<Guid> EnsureUser(string subject, string displayName, CancellationToken ct = default) =>
        (await resolver.Resolve(subject, displayName, null, ct)).UserId;
}

/// <summary>
/// Вимкнення облікового запису HRM модулем (звільнення): ролі не чіпаємо, дані лишаються, чинну сесію скидає перевірка <c>IsActive</c>.
/// Ввімкнути запис може лише той, хто його вимкнув (модуль + reference); запис, вимкнений адміністратором, модуль не вмикає.
/// Зміна йде через DbContext, тож пишеться в <c>audit.change_log</c> із module і reference.
/// </summary>
internal sealed class UserAccountLifecycle(AccessDbContext db, TimeProvider time) : IUserAccountLifecycle
{
    public async Task<AccountLifecycleResult> Deactivate(Guid userId, string module, string reference, CancellationToken ct = default)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null) return AccountLifecycleResult.NotFound;
        if (user.IsDeactivatedBy(module, reference)) return AccountLifecycleResult.AlreadyDeactivatedBySame;
        if (!user.IsActive) return AccountLifecycleResult.AlreadyInactiveByOther;
        user.DeactivateBy(module, reference, time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return AccountLifecycleResult.Deactivated;
    }

    public async Task<AccountLifecycleResult> Reactivate(Guid userId, string module, string reference, CancellationToken ct = default)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null) return AccountLifecycleResult.NotFound;
        if (user.IsActive) return AccountLifecycleResult.AlreadyActive;
        if (!user.IsDeactivatedBy(module, reference)) return AccountLifecycleResult.NotOwner;
        user.Activate();
        await db.SaveChangesAsync(ct);
        return AccountLifecycleResult.Reactivated;
    }
}
