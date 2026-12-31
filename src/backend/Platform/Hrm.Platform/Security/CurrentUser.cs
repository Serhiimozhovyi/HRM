namespace Hrm.Platform.Security;

public enum ScopeKind { Own, Subtree, Enterprise, All }

/// <summary>Призначення ролі: набір дозволів ролі, область й корінь області (підрозділ).</summary>
public sealed record RoleGrant(
    string RoleCode, IReadOnlySet<string> Permissions, ScopeKind Scope, Guid? RootDepartmentId);

public sealed record UserAccess(
    Guid UserId, string Subject, string Name, string? Email, Guid? EmployeeId, IReadOnlyList<RoleGrant> Grants)
{
    public IReadOnlySet<string> Permissions { get; } =
        Grants.SelectMany(g => g.Permissions).ToHashSet(StringComparer.Ordinal);
}

public interface ICurrentUser
{
    bool IsAuthenticated { get; }
    Guid? UserId { get; }
    Guid? EmployeeId { get; }
    string Name { get; }
    IReadOnlySet<string> Permissions { get; }
    IReadOnlyList<RoleGrant> Grants { get; }

    /// <summary>Email з токена, лише якщо ідентифікаційний сервіс (Keycloak) підтвердив його (<c>email_verified = true</c>); інакше null.</summary>
    string? VerifiedEmail { get; }
    bool Has(string permission);
}

/// <summary>Реалізація в Access: збирає права користувача за sub із Keycloak.</summary>
public interface IAccessResolver
{
    /// <summary>
    /// Створює користувача при першому вході й оновлює профіль (виклик при вході через OIDC). <paramref name="emailVerified"/> — Keycloak підтвердив
    /// email: лише тоді за ним упізнаємо працівника чи новачка й видаємо роль «працівник».
    /// </summary>
    Task<UserAccess> Provision(string subject, string name, string? email, bool emailVerified, CancellationToken ct);

    /// <summary>Користувач існує й не деактивований (періодична перевірка сесії).</summary>
    Task<bool> IsActive(string subject, CancellationToken ct);

    /// <summary>Лише читає (на кожному запиті); якщо запису ще немає, безпечно створює його.</summary>
    Task<UserAccess> Resolve(string subject, string name, string? email, CancellationToken ct);
}

/// <summary>Підрозділи, доступні користувачу для дозволу. Unrestricted — без обмеження за підрозділом.</summary>
public sealed record DepartmentScope(bool Unrestricted, IReadOnlySet<Guid> DepartmentIds, bool Own)
{
    public static readonly DepartmentScope None = new(false, new HashSet<Guid>(), false);

    public bool Allows(Guid departmentId) => Unrestricted || DepartmentIds.Contains(departmentId);
}

public interface IDataScope
{
    Task<DepartmentScope> DepartmentIds(string permission, CancellationToken ct = default);
}

public sealed class CurrentUser : ICurrentUser
{
    private UserAccess? _access;

    public bool IsAuthenticated => _access is not null;
    public Guid? UserId => _access?.UserId;
    public Guid? EmployeeId => _access?.EmployeeId;
    public string Name => _access?.Name ?? "system";
    public IReadOnlySet<string> Permissions => _access?.Permissions ?? new HashSet<string>();
    public IReadOnlyList<RoleGrant> Grants => _access?.Grants ?? [];
    public string? VerifiedEmail { get; private set; }
    public bool Has(string permission) => Permissions.Contains(permission);

    public void Set(UserAccess access, string? verifiedEmail = null)
    {
        _access = access;
        VerifiedEmail = string.IsNullOrWhiteSpace(verifiedEmail) ? null : verifiedEmail.Trim();
    }
}

public interface ICorrelation
{
    string Id { get; }
}

public sealed class Correlation : ICorrelation
{
    public string Id { get; } = System.Diagnostics.Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");
}
