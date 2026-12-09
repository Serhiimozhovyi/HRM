using Hrm.Platform.Security;
using Shouldly;

namespace Hrm.UnitTests;

public class ScopeResolverTests
{
    private static readonly Guid Root = Guid.NewGuid();
    private static readonly Guid Child = Guid.NewGuid();
    private static readonly Guid Other = Guid.NewGuid();
    private const string Read = "recruiting.requisition.read";

    private static RoleGrant Grant(ScopeKind scope, Guid? root, params string[] permissions) =>
        new("r", permissions.ToHashSet(), scope, root);

    private static Task<DepartmentScope> Resolve(params RoleGrant[] grants) =>
        ScopeResolver.Resolve(grants, Read,
            (_, _) => Task.FromResult<IReadOnlyList<Guid>>([Root, Child]),
            (_, _) => Task.FromResult<IReadOnlyList<Guid>>([Root, Child, Other]),
            CancellationToken.None);

    [Fact]
    public async Task Subtree_scope_allows_root_and_children_only()
    {
        var scope = await Resolve(Grant(ScopeKind.Subtree, Root, Read));

        scope.Allows(Root).ShouldBeTrue();
        scope.Allows(Child).ShouldBeTrue();
        scope.Allows(Other).ShouldBeFalse();
        scope.Unrestricted.ShouldBeFalse();
    }

    [Fact]
    public async Task All_scope_is_unrestricted() =>
        (await Resolve(Grant(ScopeKind.All, null, Read))).Allows(Other).ShouldBeTrue();

    [Fact]
    public async Task Enterprise_scope_covers_the_whole_enterprise() =>
        (await Resolve(Grant(ScopeKind.Enterprise, Root, Read))).Allows(Other).ShouldBeTrue();

    [Fact]
    public async Task Role_without_the_permission_gives_no_access()
    {
        var scope = await Resolve(Grant(ScopeKind.All, null, "something.else"));

        scope.Allows(Root).ShouldBeFalse();
        scope.Unrestricted.ShouldBeFalse();
    }

    [Fact]
    public async Task Scopes_of_several_assignments_are_united()
    {
        var scope = await Resolve(Grant(ScopeKind.Subtree, Root, Read), Grant(ScopeKind.Own, null, Read));

        scope.Allows(Child).ShouldBeTrue();
        scope.Own.ShouldBeTrue();
    }

    [Fact]
    public async Task Subtree_without_root_gives_nothing() =>
        (await Resolve(Grant(ScopeKind.Subtree, null, Read))).DepartmentIds.ShouldBeEmpty();
}
