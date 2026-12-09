using System.Net;
using Hrm.Modules.Psychology;
using Hrm.Platform.Persistence;
using Hrm.Platform.Web;
using Npgsql;

namespace Hrm.IntegrationTests;

/// <summary>Розділення ролей БД (SDR-0001 п. 1, ADR-0014): hrm_app не бачить psych, hrm_psych не бачить решту, журнали лише на вставку.</summary>
[Collection("hrm")]
public class PsychRolesTests(HrmFixture fx)
{
    private readonly PsychHarness _psych = new(fx);

    private async Task<string> Denied(string connection, string sql)
    {
        var ex = await Should.ThrowAsync<PostgresException>(() => fx.ExecAs(connection, sql));
        return ex.SqlState;
    }

    [Theory]
    [InlineData("psych.staff")]
    [InlineData("psych.client")]
    [InlineData("psych.slot")]
    [InlineData("psych.booking")]
    [InlineData("psych.consultation")]
    [InlineData("psych.topic")]
    [InlineData("psych.change_log")]
    [InlineData("psych.access_log")]
    [InlineData("psych.outbox_message")]
    [InlineData("psych.inbox_message")]
    public async Task Application_role_has_no_access_to_psych_tables(string table)
    {
        (await Denied(fx.AppConnectionString, $"select count(*) from {table}")).ShouldBe("42501");
        (await Denied(fx.AppConnectionString, $"delete from {table}")).ShouldBe("42501");
    }

    [Fact]
    public async Task Application_role_has_no_usage_on_psych_and_cannot_read_migration_history()
    {
        (await fx.Sql<bool>("select has_schema_privilege('hrm_app', 'psych', 'usage')")).ShouldBeFalse();
        (await Denied(fx.AppConnectionString, "select psych.purge_logs(3)")).ShouldBe("42501");
        (await fx.Sql<bool>("select has_table_privilege('hrm_app', 'org.__ef_migrations_history', 'select')")).ShouldBeFalse();
        (await Denied(fx.AppConnectionString, "select count(*) from org.__ef_migrations_history")).ShouldBe("42501");
        (await fx.Sql<bool>("select pg_has_role('hrm_app', 'hrm_psych', 'member')")).ShouldBeFalse();
    }

    [Fact]
    public async Task Application_role_keeps_dml_on_modules_but_audit_is_insert_only_and_there_is_no_ddl()
    {
        await fx.ExecAs(fx.AppConnectionString, "select count(*) from org.person");
        (await fx.Sql<bool>("select has_table_privilege('hrm_app', 'audit.change_log', 'insert') and has_table_privilege('hrm_app', 'audit.change_log', 'select')")).ShouldBeTrue();
        (await fx.Sql<bool>("select has_table_privilege('hrm_app', 'audit.change_log', 'update,delete,truncate')")).ShouldBeFalse();
        (await Denied(fx.AppConnectionString, "delete from audit.change_log")).ShouldBe("42501");
        (await Denied(fx.AppConnectionString, "create table org.zz_ddl (id int)")).ShouldBe("42501");
        (await Denied(fx.AppConnectionString, "drop table org.person")).ShouldBe("42501");
    }

    [Theory]
    [InlineData("org.person")]
    [InlineData("access.\"user\"")]
    [InlineData("platform.outbox_message")]
    [InlineData("audit.change_log")]
    [InlineData("settings.setting")]
    [InlineData("notify.inbox_item")]
    [InlineData("files.file")]
    [InlineData("portal.questionnaire")]
    public async Task Psych_role_has_no_access_outside_psych(string table)
    {
        (await Denied(fx.PsychConnectionString, $"select count(*) from {table}")).ShouldBe("42501");
        (await fx.Sql<bool>("select has_schema_privilege('hrm_psych', 'org', 'usage')")).ShouldBeFalse();
    }

    [Fact]
    public async Task Psych_role_works_inside_psych_and_logs_are_insert_only_for_everyone()
    {
        await fx.ExecAs(fx.PsychConnectionString, "select count(*) from psych.client");
        (await Denied(fx.PsychConnectionString, "update psych.access_log set reason = 'x'")).ShouldBe("42501");
        (await Denied(fx.PsychConnectionString, "delete from psych.change_log")).ShouldBe("42501");
        (await Denied(fx.PsychConnectionString, "truncate psych.access_log")).ShouldBe("42501");
        (await Denied(fx.PsychConnectionString, "select count(*) from psych.__ef_migrations_history")).ShouldBe("42501");
        (await Denied(fx.PsychConnectionString, "create table psych.zz_ddl (id int)")).ShouldBe("42501");

        // Навіть власник схеми (DBA) журнали не змінює: тригер, виняток — лише purge_logs.
        await _psych.Lead();
        (await Denied(fx.AdminConnectionString, "update psych.access_log set reason = 'x'")).ShouldBe("42501");
        (await Denied(fx.AdminConnectionString, "delete from psych.change_log")).ShouldBe("42501");
        (await Denied(fx.AdminConnectionString, "truncate psych.change_log")).ShouldBe("42501");
        (await fx.Sql<long>("select psych.purge_logs(3)")).ShouldBeGreaterThanOrEqualTo(0);
        await Should.ThrowAsync<PostgresException>(() => fx.ExecAs(fx.PsychConnectionString, "select psych.purge_logs(0)"));
    }

    [Fact]
    public async Task Matrix_verification_is_clean_and_public_grants_still_work()
    {
        await using var connection = new NpgsqlConnection(fx.AdminConnectionString);
        await connection.OpenAsync();
        (await RoleMatrix.VerifyAll(connection, [PsychologyModule.Isolation], CancellationToken.None)).ShouldBeEmpty();

        await fx.ExecAs(fx.PublicConnectionString, "select count(*) from portal.questionnaire");
        (await Denied(fx.PublicConnectionString, "select count(*) from psych.client")).ShouldBe("42501");
        (await fx.Sql<bool>("select pg_has_role('hrm_public', 'hrm_psych', 'member') or pg_has_role('hrm_public', 'hrm_app', 'member')")).ShouldBeFalse();
    }

    [Fact]
    public async Task A_module_added_on_another_branch_gets_app_grants_without_script_edits_but_not_public_ones()
    {
        try
        {
            await fx.Exec("create schema zz_newmodule; create table zz_newmodule.thing (id int primary key, note text); create sequence zz_newmodule.seq;");
            await MigrationRunner.Run(fx.BuildMigrator());

            await fx.ExecAs(fx.AppConnectionString, "insert into zz_newmodule.thing (id, note) values (1, 'x'); update zz_newmodule.thing set note = 'y'; select nextval('zz_newmodule.seq'); delete from zz_newmodule.thing");
            (await Denied(fx.PublicConnectionString, "select count(*) from zz_newmodule.thing")).ShouldBe("42501");
            (await Denied(fx.PsychConnectionString, "select count(*) from zz_newmodule.thing")).ShouldBe("42501");
        }
        finally { await fx.Exec("drop schema if exists zz_newmodule cascade"); }
    }

    [Fact]
    public async Task Broken_matrix_stops_the_migrator_and_psych_endpoints_answer_503_while_the_rest_works()
    {
        var lead = await _psych.Lead();
        var availability = fx.Factory.Services.GetRequiredService<Hrm.Modules.Psychology.Application.PsychAvailability>();
        availability.Invalidate();
        (await lead.Get($"{PsychHarness.Base}/dashboard")).StatusCode.ShouldBe(HttpStatusCode.OK);

        await fx.Exec("grant hrm_psych to hrm_app");
        try
        {
            await Should.ThrowAsync<Exception>(() => MigrationRunner.Run(fx.BuildMigrator()));

            availability.Invalidate();
            var response = await lead.Get($"{PsychHarness.Base}/dashboard");
            response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
            (await response.Code()).ShouldBe("psych_isolation_broken");
            response.Headers.CacheControl!.NoStore.ShouldBeTrue();
            (await lead.Get("/api/v1/notifications")).StatusCode.ShouldBe(HttpStatusCode.OK);
        }
        finally
        {
            await fx.Exec("revoke hrm_psych from hrm_app");
            availability.Invalidate();
        }
        (await lead.Get($"{PsychHarness.Base}/dashboard")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Missing_psych_connection_or_keys_make_the_module_unavailable()
    {
        var lead = await _psych.Lead();
        await using var broken = fx.Factory.WithWebHostBuilder(b => b.UseSetting("Psychology:Encryption:FieldKey", "not-a-key"));
        var user = await fx.CreateUser("employee", Hrm.Platform.Security.ScopeKind.Own, null);
        var http = broken.CreateClient();
        http.DefaultRequestHeaders.Add("X-Test-Sub", HrmFixture.BootstrapLeadSub);
        http.DefaultRequestHeaders.Add("X-Test-Name", "Головний");
        http.DefaultRequestHeaders.Add("X-Test-Email", "lead@example.test");
        var response = await http.GetAsync($"{PsychHarness.Base}/dashboard");
        response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        (await response.Code()).ShouldBe("psych_unavailable");
        (await lead.Get($"{PsychHarness.Base}/dashboard")).StatusCode.ShouldBe(HttpStatusCode.OK);
        _ = user;
    }
}
