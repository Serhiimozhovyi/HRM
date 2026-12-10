using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Security;

namespace Hrm.Modules.ManagerCabinet.Application;

/// <summary>
/// Область кабінету: підрозділи області <c>manager.cabinet.read</c> (<see cref="Tree"/>), вибране піддерево
/// (<see cref="Selected"/>, усе дерево області, якщо підрозділ не обрано) і кореневі підрозділи для перемикача.
/// </summary>
internal sealed record CabinetArea(
    IReadOnlyList<DepartmentNode> Tree, IReadOnlyList<DepartmentNode> Roots, IReadOnlySet<Guid> Selected, Guid? SelectedId)
{
    public bool Configured => Tree.Count > 0;
}

/// <summary>Область секції: перетин вибраного піддерева з областю дозволу-джерела (кабінет доступу не розширює).</summary>
internal sealed record SourceScope(bool Has, bool Unrestricted, bool Own, IReadOnlySet<Guid> Ids)
{
    public static readonly SourceScope None = new(false, false, false, new HashSet<Guid>());

    /// <summary>
    /// Чи є в користувача що бачити в секції для вибраного підрозділу: потрібен дозвіл-джерело, а перетин вибраного піддерева з
    /// областю джерела не порожній (або область «все», або власна область, якщо вона враховується). Без явного підрозділу —
    /// достатньо дозволу (перетин може бути порожнім: порожня секція).
    /// </summary>
    public bool VisibleFor(CabinetArea area, bool allowOwn) =>
        Has && (area.SelectedId is null || Unrestricted || Ids.Count > 0 || (allowOwn && Own));
}

internal sealed class CabinetAreaResolver(ICurrentUser user, IDataScope scope, IOrgOverview org)
{
    // Область дозволу рахується один раз на запит (scoped): раніше кожна секція перераховувала піддерево знову.
    private readonly Dictionary<string, Task<DepartmentScope>> _scopes = [];

    private Task<DepartmentScope> ScopeOf(string permission, CancellationToken ct)
    {
        if (!_scopes.TryGetValue(permission, out var task)) _scopes[permission] = task = scope.DepartmentIds(permission, ct);
        return task;
    }

    public const string CabinetPermission = "manager.cabinet.read";

    public static NotFoundException DepartmentNotFound() => new("department_not_found", "Підрозділ не знайдено.");

    /// <summary>
    /// Область користувача й вибране піддерево. Підрозділ поза областю не відрізняється від неіснуючого: 404.
    /// </summary>
    public async Task<CabinetArea> Resolve(Guid? departmentId, CancellationToken ct)
    {
        var allowed = user.Has(CabinetPermission) ? await ScopeOf(CabinetPermission, ct) : DepartmentScope.None;
        IReadOnlyList<DepartmentNode> tree = allowed.Unrestricted
            ? await org.GetDepartmentTree(null, ct)
            : allowed.DepartmentIds.Count == 0 ? [] : await org.GetDepartmentTree(allowed.DepartmentIds, ct);
        var inScope = tree.Select(d => d.Id).ToHashSet();
        var roots = tree.Where(d => d.ParentId is null || !inScope.Contains(d.ParentId.Value)).ToList();

        if (departmentId is not { } id) return new CabinetArea(tree, roots, inScope, null);
        var node = tree.FirstOrDefault(d => d.Id == id) ?? throw DepartmentNotFound();
        var selected = tree.Where(d => d.Path.StartsWith(node.Path, StringComparison.Ordinal)).Select(d => d.Id).ToHashSet();
        return new CabinetArea(tree, roots, selected, id);
    }

    /// <summary>
    /// Область секції: дозвіл-джерело й перетин вибраного піддерева з областю дозволу.
    /// </summary>
    public async Task<SourceScope> Source(CabinetArea area, string permission, CancellationToken ct)
    {
        if (!user.Has(permission)) return SourceScope.None;
        var allowed = await ScopeOf(permission, ct);
        var ids = allowed.Unrestricted ? area.Selected : area.Selected.Where(allowed.DepartmentIds.Contains).ToHashSet();
        return new SourceScope(true, allowed.Unrestricted, allowed.Own, ids);
    }

    /// <summary>404, якщо підрозділ явно запитано, а в області секції для нього нічого немає (чужий підрозділ).</summary>
    public static void EnsureVisible(CabinetArea area, SourceScope source, bool allowOwn = false)
    {
        if (!source.VisibleFor(area, allowOwn)) throw DepartmentNotFound();
    }
}
