using Npgsql;

namespace Hrm.Platform.Persistence;

/// <summary>
/// Схема, доступна лише власній ролі БД модуля (SDR-0001, п. 1; ADR-0014): <c>psych</c> ↔ <c>hrm_psych</c>.
/// Модуль реєструє її як singleton; <c>AppRoleGrants</c> не видає <c>hrm_app</c> нічого в такій схемі, а перевірка матриці
/// вимагає, щоб роль модуля не мала прав поза схемою. <paramref name="InsertOnlyTables"/> — таблиці лише на вставку
/// (журнали): роль модуля не має <c>update</c>/<c>delete</c>/<c>truncate</c>.
/// </summary>
public sealed record IsolatedSchemaRole(string Role, string Schema, IReadOnlyList<string> InsertOnlyTables);

/// <summary>
/// Перевірка матриці ролей БД через <c>has_schema_privilege</c>/<c>has_table_privilege</c>: її виконують Hrm.Migrator після грантів
/// (порушення поза Local зупиняють деплой) і Hrm.Web/Worker під власними підключеннями (порушення вимикає модуль).
/// Повертає українські описи порушень; порожній список — матриця цілісна.
/// </summary>
public static class RoleMatrix
{
    public const string AppRole = "hrm_app";

    private const string TablePrivileges = "select,insert,update,delete,truncate,references,trigger";
    private const string SequencePrivileges = "usage,select,update";

    /// <summary>Роль застосунку: не власник, не superuser, без BYPASSRLS, жодних прав в ізольованих схемах, не член ролей модулів.</summary>
    public static async Task<IReadOnlyList<string>> AppViolations(
        NpgsqlConnection connection, string role, IReadOnlyList<IsolatedSchemaRole> isolated, CancellationToken ct)
    {
        var problems = new List<string>();
        await Common(connection, role, problems, ct);
        foreach (var spec in isolated)
        {
            if (await Flag(connection, "select to_regnamespace(@s) is not null and has_schema_privilege(@r, @s, 'usage')", role, spec.Schema, ct))
                problems.Add($"Роль {role} має usage на схему {spec.Schema}.");
            var tables = await Count(connection, SchemaObjectPrivileges, role, spec.Schema, ct);
            if (tables > 0) problems.Add($"Роль {role} має права на {tables} об'єктів схеми {spec.Schema}.");
            if (await Exists(connection, spec.Role) && await Flag(connection, "select pg_has_role(@r, @s, 'member')", role, spec.Role, ct))
                problems.Add($"Роль {role} є членом ролі {spec.Role}.");
            await OwnerMembership(connection, role, spec.Schema, problems, ct);
        }
        return problems;
    }

    /// <summary>
    /// Роль модуля: права лише у своїй схемі; поза нею (крім <c>public</c> без таблиць) — жодних; без доступу до
    /// <c>__ef_migrations_history</c>; журнали лише на вставку; не член <paramref name="appRole"/>.
    /// </summary>
    public static async Task<IReadOnlyList<string>> IsolatedViolations(
        NpgsqlConnection connection, string role, IsolatedSchemaRole spec, string appRole, CancellationToken ct)
    {
        var problems = new List<string>();
        await Common(connection, role, problems, ct);
        const string others = """
            select count(*) from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname <> @s and n.nspname not like 'pg\_%' and n.nspname <> 'information_schema'
              and ((c.relkind in ('r','p','v','m') and (has_table_privilege(@r, c.oid, 'select,insert,update,delete,truncate,references,trigger')
                    or has_any_column_privilege(@r, c.oid, 'select,insert,update,references')))
                or (c.relkind = 'S' and has_sequence_privilege(@r, c.oid, 'usage,select,update')))
            """;
        var foreign = await Count(connection, others, role, spec.Schema, ct);
        if (foreign > 0) problems.Add($"Роль {role} має права на {foreign} об'єктів поза схемою {spec.Schema}.");

        const string foreignSchemas = """
            select count(*) from pg_namespace n
            where n.nspname <> @s and n.nspname <> 'public' and n.nspname not like 'pg\_%' and n.nspname <> 'information_schema'
              and has_schema_privilege(@r, n.oid, 'usage')
            """;
        var schemas = await Count(connection, foreignSchemas, role, spec.Schema, ct);
        if (schemas > 0) problems.Add($"Роль {role} має usage на {schemas} схем, окрім {spec.Schema}.");

        const string history = """
            select count(*) from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname = @s and c.relname = '__ef_migrations_history' and has_table_privilege(@r, c.oid, 'select,insert,update,delete,truncate,references,trigger')
            """;
        if (await Count(connection, history, role, spec.Schema, ct) > 0)
            problems.Add($"Роль {role} має права на {spec.Schema}.__ef_migrations_history.");

        foreach (var table in spec.InsertOnlyTables)
        {
            await using var cmd = new NpgsqlCommand("""
                select count(*) from pg_class c join pg_namespace n on n.oid = c.relnamespace
                where n.nspname = @s and c.relname = @t and has_table_privilege(@r, c.oid, 'update,delete,truncate,references,trigger')
                """, connection);
            cmd.Parameters.AddWithValue("r", role);
            cmd.Parameters.AddWithValue("s", spec.Schema);
            cmd.Parameters.AddWithValue("t", table);
            if ((long)(await cmd.ExecuteScalarAsync(ct))! > 0) problems.Add($"Роль {role} може змінювати журнал {spec.Schema}.{table} (лише select, insert).");
        }
        if (await Exists(connection, appRole) && await Flag(connection, "select pg_has_role(@r, @s, 'member')", role, appRole, ct))
            problems.Add($"Роль {role} є членом ролі {appRole}.");
        await OwnerMembership(connection, role, spec.Schema, problems, ct);
        problems.AddRange(await ForeignAclHolders(connection, spec, ct));
        return problems;
    }

    /// <summary>
    /// Хто, крім власника схеми й ролі модуля, має будь-який запис ACL в ізольованій схемі (схема, таблиці, колонки, функції,
    /// типові права) або є членом ролі модуля. Будь-який такий запис — порушення: скрипт грантів модуля їх знімає.
    /// </summary>
    public static async Task<IReadOnlyList<string>> ForeignAclHolders(NpgsqlConnection connection, IsolatedSchemaRole spec, CancellationToken ct)
    {
        const string sql = """
            with owner as (select nspowner as oid from pg_namespace where nspname = @s),
            acl as (
              select (aclexplode(n.nspacl)).grantee as grantee from pg_namespace n where n.nspname = @s and n.nspacl is not null
              union all
              select (aclexplode(c.relacl)).grantee from pg_class c join pg_namespace n on n.oid = c.relnamespace where n.nspname = @s and c.relacl is not null
              union all
              select (aclexplode(a.attacl)).grantee from pg_attribute a join pg_class c on c.oid = a.attrelid join pg_namespace n on n.oid = c.relnamespace
                where n.nspname = @s and a.attacl is not null
              union all
              select (aclexplode(p.proacl)).grantee from pg_proc p join pg_namespace n on n.oid = p.pronamespace where n.nspname = @s and p.proacl is not null
              union all
              select (aclexplode(d.defaclacl)).grantee from pg_default_acl d join pg_namespace n on n.oid = d.defaclnamespace where n.nspname = @s
            )
            select distinct coalesce(r.rolname, 'PUBLIC') from acl
            left join pg_roles r on r.oid = acl.grantee
            where acl.grantee <> (select oid from owner) and coalesce(r.rolname, 'PUBLIC') <> @r
            union
            select distinct m.rolname from pg_auth_members am
            join pg_roles g on g.oid = am.roleid and g.rolname = @r
            join pg_roles m on m.oid = am.member
            where not m.rolsuper and m.oid <> (select oid from owner) and pg_has_role(m.oid, g.oid, 'USAGE')
            """;
        var problems = new List<string>();
        await using var cmd = new NpgsqlCommand(sql, connection);
        cmd.Parameters.AddWithValue("r", spec.Role);
        cmd.Parameters.AddWithValue("s", spec.Schema);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            problems.Add($"Роль {reader.GetString(0)} має права в схемі {spec.Schema} або членство в {spec.Role} (дозволено лише власнику й {spec.Role}).");
        return problems;
    }

    /// <summary>Роль хоста не може бути членом власника ізольованої схеми: членство дає всі права власника.</summary>
    private static async Task OwnerMembership(NpgsqlConnection connection, string role, string schema, List<string> problems, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            select coalesce((select pg_has_role(@r, n.nspowner, 'member') from pg_namespace n where n.nspname = @s), false)
            """, connection);
        cmd.Parameters.AddWithValue("r", role);
        cmd.Parameters.AddWithValue("s", schema);
        if ((bool)(await cmd.ExecuteScalarAsync(ct))!) problems.Add($"Роль {role} є членом власника схеми {schema}.");
    }

    /// <summary>Усі порушення матриці за іменами ролей (для Hrm.Migrator).</summary>
    public static async Task<IReadOnlyList<string>> VerifyAll(
        NpgsqlConnection connection, IReadOnlyList<IsolatedSchemaRole> isolated, CancellationToken ct)
    {
        var problems = new List<string>();
        if (!await Exists(connection, AppRole)) problems.Add($"Роль {AppRole} не існує (створіть її за deploy/README.md).");
        else problems.AddRange(await AppViolations(connection, AppRole, isolated, ct));
        foreach (var spec in isolated)
        {
            if (!await Exists(connection, spec.Role)) problems.Add($"Роль {spec.Role} не існує (створіть її за deploy/README.md).");
            else problems.AddRange(await IsolatedViolations(connection, spec.Role, spec, AppRole, ct));
        }
        foreach (var a in isolated)
            foreach (var b in isolated.Where(b => b != a))
                if (await Exists(connection, a.Role) && await Exists(connection, b.Role) && await Flag(connection, "select pg_has_role(@r, @s, 'member')", a.Role, b.Role, ct))
                    problems.Add($"Роль {a.Role} є членом ролі {b.Role}.");
        return problems;
    }

    private const string SchemaObjectPrivileges = """
        select count(*) from pg_class c join pg_namespace n on n.oid = c.relnamespace
        where n.nspname = @s
          and ((c.relkind in ('r','p','v','m') and (has_table_privilege(@r, c.oid, 'select,insert,update,delete,truncate,references,trigger')
                or has_any_column_privilege(@r, c.oid, 'select,insert,update,references')))
            or (c.relkind = 'S' and has_sequence_privilege(@r, c.oid, 'usage,select,update')))
        """;

    private static async Task Common(NpgsqlConnection connection, string role, List<string> problems, CancellationToken ct)
    {
        if (await Flag(connection, "select coalesce((select rolsuper or rolbypassrls or rolcreaterole from pg_roles where rolname = @r), false)", role, null, ct))
            problems.Add($"Роль {role} має SUPERUSER, BYPASSRLS або CREATEROLE.");
        // PostgreSQL 14+: вбудовані ролі читання/запису всіх даних обходять гранти на схеми.
        if (await Flag(connection, """
                select coalesce((select pg_has_role(@r, to_regrole('pg_read_all_data'), 'member') where to_regrole('pg_read_all_data') is not null), false)
                    or coalesce((select pg_has_role(@r, to_regrole('pg_write_all_data'), 'member') where to_regrole('pg_write_all_data') is not null), false)
                """, role, null, ct))
            problems.Add($"Роль {role} є членом pg_read_all_data або pg_write_all_data.");
        if (await Flag(connection, """
                select exists (select 1 from pg_namespace n join pg_roles r on r.oid = n.nspowner where r.rolname = @r)
                    or exists (select 1 from pg_class c join pg_roles r on r.oid = c.relowner where r.rolname = @r)
                """, role, null, ct))
            problems.Add($"Роль {role} є власником схем чи таблиць (власник — лише hrm_migrator).");
    }

    private static async Task<bool> Exists(NpgsqlConnection connection, string role) =>
        await Flag(connection, "select exists (select 1 from pg_roles where rolname = @r)", role, null, CancellationToken.None);

    private static async Task<bool> Flag(NpgsqlConnection connection, string sql, string role, string? other, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(sql, connection);
        cmd.Parameters.AddWithValue("r", role);
        if (other is not null) cmd.Parameters.AddWithValue("s", other);
        return (bool)(await cmd.ExecuteScalarAsync(ct))!;
    }

    private static async Task<long> Count(NpgsqlConnection connection, string sql, string role, string schema, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(sql, connection);
        cmd.Parameters.AddWithValue("r", role);
        cmd.Parameters.AddWithValue("s", schema);
        return (long)(await cmd.ExecuteScalarAsync(ct))!;
    }
}

/// <summary>Крок Hrm.Migrator між міграціями й грантами (напр. установка схеми Hangfire від імені власника).</summary>
public interface IMigrationStep
{
    string Name { get; }
    Task Run(IServiceProvider services, CancellationToken ct);
}
