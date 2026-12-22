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

    /// <summary>Q-360: hr_admin видає будь-яку роль, крім психологічних, у межах власної області; інші адміністратори — лише «підмножину».</summary>
    [Fact]
    public async Task Hr_admin_assigns_every_role_except_the_psychologists_within_own_scope()
    {
        var hrAdmin = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var itAdmin = fx.ClientFor(await fx.CreateUser("it_admin", ScopeKind.All, null));
        var target = await fx.CreateUser("recruiter", ScopeKind.Own, null);
        foreach (var role in new[]
                 {
                     "employee", "hiring_manager", "hrbp", "learning_admin", "cnb", "security", "finance", "military_clerk", "military_lead",
                     "veteran_coordinator", "veteran_lead", "it_admin"
                 })
        {
            if (role != "it_admin")
                (await (await itAdmin.Post(Url, Assign(target, role, "all"))).Code()).ShouldBe("role_exceeds_permissions", role);
            (await hrAdmin.Post(Url, Assign(target, role, "all"))).StatusCode.ShouldBe(HttpStatusCode.Created, role);
        }
        foreach (var role in new[] { "psychologist", "psych_lead" })
            (await (await hrAdmin.Post(Url, Assign(target, role, "all"))).Code()).ShouldBe("role_managed_by_module", role);

        var org = await fx.ImportSample(hrAdmin, Guid.NewGuid().ToString("N")[..6]);
        var local = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.Subtree, org.Sales));
        (await (await local.Post(Url, Assign(target, "hrbp", "enterprise", org.Sales))).Code()).ShouldBe("scope_exceeds_permissions");
        (await local.Post(Url, Assign(target, "hrbp", "subtree", org.Sales))).StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    private const string Search = "/api/v1/access/users/search";

    /// <summary>Екран «Користувачі й ролі»: знайти, видати, побачити, зняти; одразу після зняття права немає.</summary>
    [Fact]
    public async Task Admin_finds_a_user_assigns_and_revokes_a_role()
    {
        var hrAdminUser = await fx.CreateUser("hr_admin", ScopeKind.All, null);
        var hrAdmin = fx.ClientFor(hrAdminUser);
        var target = await fx.CreateUser("employee", ScopeKind.Own, null);
        var tag = $"Пошуковий{Guid.NewGuid():N}"[..18];
        await fx.Exec($"update access.\"user\" set name = '{tag}' where id = '{target.Id}'");

        var created = await hrAdmin.Post(Url, Assign(target, "cnb", "all"));
        var assignment = (await hrAdmin.Read<JsonNode>(created))["id"]!.GetValue<Guid>();
        async Task<JsonNode> Card() => (await hrAdmin.Read<JsonNode>(await hrAdmin.Post(Search, new { query = tag.ToLowerInvariant() })))["items"]!.AsArray().ShouldHaveSingleItem()!;
        var roles = (await Card())["roles"]!.AsArray();
        roles.Select(r => (string)r!["roleCode"]!).ShouldBe(["cnb", "employee"], ignoreOrder: true);
        roles.ShouldAllBe(r => (bool)r!["canRevoke"]!);

        (await hrAdmin.Delete($"{Url}/{assignment}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Card())["roles"]!.AsArray().Select(r => (string)r!["roleCode"]!).ShouldBe(["employee"]);
        (await (await hrAdmin.Delete($"{Url}/{assignment}")).Code()).ShouldBe("assignment_not_found");
    }

    [Fact]
    public async Task Revoking_follows_the_same_limits_as_assigning()
    {
        var hrAdminUser = await fx.CreateUser("hr_admin", ScopeKind.All, null);
        var itAdmin = fx.ClientFor(await fx.CreateUser("it_admin", ScopeKind.All, null));
        async Task<string> AssignmentOf(TestUser u) => (await fx.Sql<Guid>($"select id from access.role_assignment where user_id = '{u.Id}'")).ToString();

        // Себе — ні; психолога знімає лише модуль; роль, якої не можна видати, не можна й зняти.
        (await (await fx.ClientFor(hrAdminUser).Delete($"{Url}/{await AssignmentOf(hrAdminUser)}")).Code()).ShouldBe("self_assignment");
        var psychologist = await fx.CreateUser("psychologist", ScopeKind.All, null);
        (await (await fx.ClientFor(hrAdminUser).Delete($"{Url}/{await AssignmentOf(psychologist)}")).Code()).ShouldBe("role_managed_by_module");
        (await (await itAdmin.Delete($"{Url}/{await AssignmentOf(hrAdminUser)}")).Code()).ShouldBe("role_exceeds_permissions");

        // Адміністратор підрозділу не бачить і не чіпає людей поза ним; рівно ту саму відповідь дає неіснуюче призначення.
        var admin = fx.ClientFor(hrAdminUser);
        var org = await fx.ImportSample(admin, Guid.NewGuid().ToString("N")[..6]);
        var local = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.Subtree, org.Sales));
        var outsider = await fx.CreateUser("cnb", ScopeKind.All, null);
        (await (await local.Delete($"{Url}/{await AssignmentOf(outsider)}")).Code()).ShouldBe("assignment_not_found");
        var insider = await fx.CreateUser("hrbp", ScopeKind.Subtree, org.Sales);
        var tag = $"Межовий{Guid.NewGuid():N}"[..16];
        await fx.Exec($"update access.\"user\" set name = '{tag}' where id in ('{outsider.Id}', '{insider.Id}')");
        var found = (await local.Read<JsonNode>(await local.Post(Search, new { query = tag })))["items"]!.AsArray();
        found.Select(i => i!["id"]!.GetValue<Guid>()).ShouldBe([insider.Id]);
        (await local.Delete($"{Url}/{await AssignmentOf(insider)}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // Рекрутер екрана не має.
        (await fx.ClientFor(await fx.CreateUser("recruiter", ScopeKind.All, null)).Post(Search, new { })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var assignable = (await local.Read<JsonNode>(await local.Get("/api/v1/access/assignable-roles"))).AsArray();
        assignable.Select(r => (string)r!["code"]!).ShouldContain("cnb");
        assignable.Select(r => (string)r!["code"]!).ShouldNotContain("psychologist");
        assignable.ShouldAllBe(r => !(bool)r!["canAll"]!);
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
