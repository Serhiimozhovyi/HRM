namespace Hrm.Modules.Access.Contracts;

public sealed record UserRef(Guid UserId, string Name, string? Email);

public interface IAccessDirectory
{
    /// <summary>Користувачі з роллю, чия область видимості охоплює підрозділ.</summary>
    Task<IReadOnlyList<UserRef>> FindUsersByRole(string roleCode, Guid departmentId, CancellationToken ct = default);

    /// <summary>Імена й email користувачів за ідентифікаторами (відсутні в результаті пропускаються).</summary>
    Task<IReadOnlyList<UserRef>> GetUsers(IReadOnlyCollection<Guid> userIds, CancellationToken ct = default);

    /// <summary>Активні користувачі за фрагментом імені чи email (для вибору наставника, керівника, облікового запису новачка).</summary>
    Task<IReadOnlyList<UserRef>> SearchUsers(string query, int take, CancellationToken ct = default);
}
