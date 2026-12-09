namespace Hrm.Modules.Access.Contracts;

public sealed record UserRef(Guid UserId, string Name, string? Email);

public interface IAccessDirectory
{
    /// <summary>Користувачі з роллю, чия область видимості охоплює підрозділ.</summary>
    Task<IReadOnlyList<UserRef>> FindUsersByRole(string roleCode, Guid departmentId, CancellationToken ct = default);
}
