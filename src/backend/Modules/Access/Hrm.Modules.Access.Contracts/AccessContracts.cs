namespace Hrm.Modules.Access.Contracts;

public sealed record UserRef(Guid UserId, string Name, string? Email);

public interface IAccessDirectory
{
    /// <summary>Користувачі з роллю, чия область видимості охоплює підрозділ.</summary>
    Task<IReadOnlyList<UserRef>> FindUsersByRole(string roleCode, Guid departmentId, CancellationToken ct = default);

    /// <summary>Імена й email користувачів за ідентифікаторами (відсутні в результаті пропускаються).</summary>
    Task<IReadOnlyList<UserRef>> GetUsers(IReadOnlyCollection<Guid> userIds, CancellationToken ct = default);
}

/// <summary>
/// Призначення ролей, якими керує інший модуль (<c>role.managed_by</c>; напр. <c>psychologist</c> — Psychology). Адміністратор
/// через <c>POST /access/assignments</c> такі ролі видати не може (422 <c>role_managed_by_module</c>); модуль-власник призначає
/// їх цією командою. Область — «власні».
/// </summary>
public interface IModuleRoleAssignments
{
    /// <summary>Видає (<paramref name="on"/>) або забирає роль. Роль має бути закріплена за <paramref name="module"/>. Ідемпотентно.</summary>
    Task Set(string module, Guid userId, string roleCode, bool on, CancellationToken ct = default);

    /// <summary>Користувач за sub із Keycloak; створюється (без ролей), якщо ще не входив. Для bootstrap першого головного психолога.</summary>
    Task<Guid> EnsureUser(string subject, string displayName, CancellationToken ct = default);
}
