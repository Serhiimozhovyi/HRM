namespace Hrm.Platform.Security;

public static class ScopeResolver
{
    /// <summary>
    /// Об'єднує області всіх призначень, роль яких має дозвіл. Піддерево й підприємство — через довідники Org.
    /// </summary>
    public static async Task<DepartmentScope> Resolve(
        IEnumerable<RoleGrant> grants, string permission,
        Func<Guid, CancellationToken, Task<IReadOnlyList<Guid>>> subtree,
        Func<Guid, CancellationToken, Task<IReadOnlyList<Guid>>> enterprise,
        CancellationToken ct)
    {
        var ids = new HashSet<Guid>();
        var own = false;
        foreach (var g in grants.Where(g => g.Permissions.Contains(permission)))
        {
            switch (g.Scope)
            {
                case ScopeKind.All:
                    return new DepartmentScope(true, ids, own);
                case ScopeKind.Own:
                    own = true;
                    break;
                case ScopeKind.Subtree when g.RootDepartmentId is { } root:
                    ids.UnionWith(await subtree(root, ct));
                    break;
                case ScopeKind.Enterprise when g.RootDepartmentId is { } root:
                    ids.UnionWith(await enterprise(root, ct));
                    break;
            }
        }
        return new DepartmentScope(false, ids, own);
    }
}
