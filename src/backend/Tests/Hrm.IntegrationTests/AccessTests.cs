using System.Net;
using System.Text.Json.Nodes;
using Hrm.Modules.Access.Contracts;
using Hrm.Platform.Security;
using Npgsql;

namespace Hrm.IntegrationTests;

[Collection("hrm")]
public class AccessTests(HrmFixture fx)
{
    private static object Assign(TestUser user, string role, string scope, Guid? root = null) =>
        new { userId = user.Id, roleCode = role, scope, rootDepartmentId = root };

    private const string Url = "/api/v1/access/assignments";

    /// <summary>Роль із мінімумом прав, яку може видати будь-хто з дозволом призначень (колишній «psychologist» тепер керується модулем Psychology).</summary>
    private async Task<string> LowRole()
    {
        await fx.Exec("""
            insert into access.role (id, code, name, is_system, created_at) values (md5('access.role:test_low')::uuid, 'test_low', 'Тест: мінімальна роль', false, now()) on conflict (code) do nothing;
            insert into access.role_permission (role_id, permission_code) values (md5('access.role:test_low')::uuid, 'access.me.read') on conflict do nothing;
            """);
        return "test_low";
    }

    [Fact]
    public async Task Self_assignment_is_forbidden()
    {
        var me = await fx.CreateUser("hr_admin", ScopeKind.All, null);
        var response = await fx.ClientFor(me).Post(Url, Assign(me, "employee", "all"));

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await response.Code()).ShouldBe("self_assignment");
    }

    [Fact]
    public async Task Role_with_permissions_the_caller_lacks_cannot_be_granted()
    {
        var itAdmin = fx.ClientFor(await fx.CreateUser("it_admin", ScopeKind.All, null));
        var target = await fx.CreateUser("employee", ScopeKind.Own, null);

        var response = await itAdmin.Post(Url, Assign(target, "hr_admin", "all"));

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await response.Code()).ShouldBe("role_exceeds_permissions");
        (await itAdmin.Post(Url, Assign(target, await LowRole(), "all"))).StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    /// <summary>
    /// Виняток із перевірки «підмножини» — лише дозвіл із позначкою GrantedWithRole (висновок психолога в recruiter/hiring_manager, ADR-0024):
    /// роль, яку видає адміністратор, але з ізольованим psych.*, як і раніше відхиляється.
    /// </summary>
    [Fact]
    public async Task Only_the_conclusion_permission_is_exempt_from_the_subset_check_when_assigning_a_role()
    {
        var code = $"test_iso_{Guid.NewGuid():N}"[..20];
        await fx.Exec($"""
            insert into access.role (id, code, name, is_system, created_at) values (md5('access.role:{code}')::uuid, '{code}', 'Тест: ізольований psych', false, now());
            insert into access.role_permission (role_id, permission_code) values (md5('access.role:{code}')::uuid, 'access.me.read'), (md5('access.role:{code}')::uuid, 'psych.workspace');
            """);
        try
        {
            var hrAdmin = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
            var target = await fx.CreateUser("employee", ScopeKind.Own, null);

            var isolated = await hrAdmin.Post(Url, Assign(target, code, "all"));
            isolated.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await isolated.Code()).ShouldBe("role_exceeds_permissions");

            // hr_admin не має recruiting.psych-conclusion.read, але рекрутера призначає.
            (await hrAdmin.Post(Url, Assign(target, "recruiter", "all"))).StatusCode.ShouldBe(HttpStatusCode.Created);
        }
        finally
        {
            await fx.Exec($"""
                delete from access.role_assignment where role_id = md5('access.role:{code}')::uuid;
                delete from access.role_permission where role_id = md5('access.role:{code}')::uuid;
                delete from access.role where code = '{code}';
                """);
        }
    }

    /// <summary>Q-360: перелік ролей, які hr_admin видає без власних прав цих ролей; решта й інші адміністратори — ні.</summary>
    [Fact]
    public async Task Hr_admin_assigns_only_the_listed_roles_beyond_own_permissions_and_within_own_scope()
    {
        var hrAdmin = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var itAdmin = fx.ClientFor(await fx.CreateUser("it_admin", ScopeKind.All, null));
        var target = await fx.CreateUser("recruiter", ScopeKind.Own, null);
        foreach (var role in new[] { "employee", "hiring_manager", "hrbp", "learning_admin" })
        {
            var denied = await itAdmin.Post(Url, Assign(target, role, "all"));
            (await denied.Code()).ShouldBe("role_exceeds_permissions", role);
            (await hrAdmin.Post(Url, Assign(target, role, "all"))).StatusCode.ShouldBe(HttpStatusCode.Created, role);
        }
        foreach (var role in new[] { "cnb", "security", "finance", "military_clerk", "military_lead", "veteran_coordinator", "veteran_lead", "it_admin" })
        {
            var denied = await hrAdmin.Post(Url, Assign(target, role, "all"));
            denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden, role);
            (await denied.Code()).ShouldBe("role_exceeds_permissions", role);
        }

        var org = await fx.ImportSample(hrAdmin, Guid.NewGuid().ToString("N")[..6]);
        var local = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.Subtree, org.Sales));
        (await (await local.Post(Url, Assign(target, "hrbp", "enterprise", org.Sales))).Code()).ShouldBe("scope_exceeds_permissions");
        (await local.Post(Url, Assign(target, "hrbp", "subtree", org.Sales))).StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Scope_cannot_be_wider_than_the_callers_own()
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        var admin = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var org = await fx.ImportSample(admin, tag);
        var caller = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.Subtree, org.Sales));
        var target = await fx.CreateUser("employee", ScopeKind.Own, null);

        (await caller.Post(Url, Assign(target, "recruiter", "all"))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var enterprise = await caller.Post(Url, Assign(target, "recruiter", "enterprise", org.Sales));
        enterprise.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await enterprise.Code()).ShouldBe("scope_exceeds_permissions");
        (await caller.Post(Url, Assign(target, "recruiter", "subtree", org.Hr))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        (await caller.Post(Url, Assign(target, "recruiter", "subtree", org.East))).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await caller.Post(Url, Assign(target, "recruiter", "subtree", org.Sales))).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await caller.Post(Url, Assign(target, await LowRole(), "own"))).StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Enterprise_caller_can_grant_subtree_inside_the_enterprise()
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        var admin = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var org = await fx.ImportSample(admin, tag);
        var caller = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.Enterprise, org.Hq));
        var target = await fx.CreateUser("employee", ScopeKind.Own, null);

        (await caller.Post(Url, Assign(target, "recruiter", "enterprise", org.Sales))).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await caller.Post(Url, Assign(target, "recruiter", "subtree", org.West))).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await caller.Post(Url, Assign(target, "recruiter", "all"))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Root_department_is_required_for_subtree_forbidden_for_own_and_must_exist()
    {
        var admin = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var target = await fx.CreateUser("employee", ScopeKind.Own, null);

        (await admin.Post(Url, Assign(target, "recruiter", "subtree"))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await admin.Post(Url, Assign(target, "recruiter", "enterprise"))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await admin.Post(Url, Assign(target, "recruiter", "own", Guid.NewGuid()))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await admin.Post(Url, Assign(target, "recruiter", "all", Guid.NewGuid()))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var missing = await admin.Post(Url, Assign(target, "recruiter", "subtree", Guid.NewGuid()));
        missing.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await missing.Code()).ShouldBe("department_not_found");
    }

    [Fact]
    public async Task Duplicate_assignment_is_a_conflict_and_the_database_forbids_duplicates_with_null_root()
    {
        var admin = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var target = await fx.CreateUser("employee", ScopeKind.Own, null);

        (await admin.Post(Url, Assign(target, "recruiter", "all"))).StatusCode.ShouldBe(HttpStatusCode.Created);
        var again = await admin.Post(Url, Assign(target, "recruiter", "all"));
        again.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await again.Code()).ShouldBe("assignment_exists");

        var ex = await Should.ThrowAsync<PostgresException>(() => fx.Exec($"""
            insert into access.role_assignment (id, user_id, role_id, scope, root_department_id, created_at)
            select gen_random_uuid(), user_id, role_id, scope, null, now() from access.role_assignment where user_id = '{target.Id}' and scope = 'all' limit 1
            """));
        ex.SqlState.ShouldBe(PostgresErrorCodes.UniqueViolation);
    }

    [Fact]
    public async Task First_login_race_creates_a_single_user()
    {
        var subject = Guid.NewGuid().ToString();
        var results = await Task.WhenAll(Enumerable.Range(0, 12).Select(async _ =>
        {
            await using var scope = fx.Factory.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<IAccessResolver>()
                .Resolve(subject, "Новий Користувач", "new@example.test", CancellationToken.None);
        }));

        results.Select(r => r.UserId).Distinct().Count().ShouldBe(1);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from access.\"user\" where keycloak_id = '{subject}'")).ShouldBe(1);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from audit.change_log where entity_id = '{results[0].UserId}' and action = 'create'")).ShouldBe(1);
    }

    [Fact]
    public async Task Deactivated_user_loses_access_and_session_check_fails()
    {
        var user = await fx.CreateUser("hr_admin", ScopeKind.All, null);
        var client = fx.ClientFor(user);
        (await client.Get("/api/v1/me")).StatusCode.ShouldBe(HttpStatusCode.OK);
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var resolver = scope.ServiceProvider.GetRequiredService<IAccessResolver>();
        (await resolver.IsActive(user.Subject, CancellationToken.None)).ShouldBeTrue();

        await fx.Exec($"update access.\"user\" set is_active = false where id = '{user.Id}'");

        (await resolver.IsActive(user.Subject, CancellationToken.None)).ShouldBeFalse();
        (await client.Get("/api/v1/me")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }
}
