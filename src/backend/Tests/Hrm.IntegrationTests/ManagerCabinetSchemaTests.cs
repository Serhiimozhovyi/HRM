using Hrm.Platform.Persistence;
using Hrm.Platform.Web;

namespace Hrm.IntegrationTests;

/// <summary>Модуль без таблиць і міграцій (ManagerCabinet, схема <c>mgr</c>): гранти ролі застосунку й створення схеми не ламаються.</summary>
[Collection("hrm")]
public class ManagerCabinetSchemaTests(HrmFixture fx)
{
    private const string Count = "select count(*)::int as \"Value\" from ";

    [Fact]
    public async Task Module_schema_exists_empty_and_app_role_has_usage_without_any_tables()
    {
        (await fx.Sql<int>($"{Count}pg_namespace where nspname = 'mgr'")).ShouldBe(1);
        (await fx.Sql<int>($"{Count}pg_class c join pg_namespace n on n.oid = c.relnamespace where n.nspname = 'mgr' and c.relkind in ('r', 'p', 'S', 'v')")).ShouldBe(0);
        (await fx.Sql<bool>("select has_schema_privilege('hrm_app', 'mgr', 'usage')")).ShouldBeTrue();
        (await fx.Sql<int>($"{Count}pg_tables where tablename = '__ef_migrations_history' and schemaname = 'mgr'")).ShouldBe(0);
    }

    [Fact]
    public async Task Grants_skip_a_schema_that_does_not_exist_and_survive_dropping_the_empty_module_schema()
    {
        var withMissing = AppRoleGrants.Create(["zz_missing_schema", "mgr"], []);
        await fx.Exec(withMissing.Sql);
        (await fx.Sql<int>($"{Count}pg_namespace where nspname = 'zz_missing_schema'")).ShouldBe(0);

        var catalog = AppRoleGrants.Create(ModuleCatalog.All.Select(m => m.Schema).Concat(MigrationRunner.ExtraSchemas), []);
        try
        {
            await fx.Exec("drop schema mgr");
            await fx.Exec(catalog.Sql);
            (await fx.Sql<int>($"{Count}pg_namespace where nspname = 'mgr'")).ShouldBe(0);
        }
        finally
        {
            await MigrationRunner.Run(fx.BuildMigrator());
        }
        (await fx.Sql<int>($"{Count}pg_namespace where nspname = 'mgr'")).ShouldBe(1);
        (await fx.Sql<bool>("select has_schema_privilege('hrm_app', 'mgr', 'usage')")).ShouldBeTrue();
        (await fx.Sql<int>($"{Count}pg_class c join pg_namespace n on n.oid = c.relnamespace where n.nspname = 'mgr' and c.relkind in ('r', 'p')")).ShouldBe(0);
    }
}
