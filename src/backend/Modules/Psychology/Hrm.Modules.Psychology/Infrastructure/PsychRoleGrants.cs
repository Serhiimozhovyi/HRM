using Hrm.Platform.Persistence;

namespace Hrm.Modules.Psychology.Infrastructure;

/// <summary>
/// Роль БД <c>hrm_psych</c> (SDR-0001, ADR-0014): права лише у схемі <c>psych</c>. Скрипт виконує Hrm.Migrator після міграцій
/// при кожному запуску: створює роль без входу (якщо немає й дозволено); знімає всі права в <c>psych</c> (схема, таблиці й
/// колонки, послідовності, функції) з PUBLIC і з <b>кожної</b> ролі, що має там запис ACL (<c>aclexplode</c>), окрім власника
/// схеми й <c>hrm_psych</c> — не лише з відомих <c>hrm_app</c>/<c>hrm_public</c>; видає DML на таблиці, крім журналів
/// (<c>change_log</c>, <c>access_log</c> — лише <c>select, insert</c>), закриває <c>__ef_migrations_history</c> і дає <c>execute</c>
/// на <c>psych.purge_logs</c>. Нічого поза <c>psych</c> не видається. <c>alter default privileges … in schema</c> не
/// використовується: на рівні схеми він лише додає права, а забрати типовий <c>execute</c> для PUBLIC не може — тому нові
/// функції закриваються явним <c>revoke … on all functions</c> при кожному запуску.
/// </summary>
internal static class PsychRoleGrants
{
    public const string Role = "hrm_psych";

    public static DatabaseGrants Script { get; } = new(Role, """
        do $$
        declare
          r record;
          owner_oid oid;
        begin
          if not exists (select 1 from pg_roles where rolname = 'hrm_psych') then
            begin
              create role hrm_psych nologin;
            exception when insufficient_privilege then
              raise notice 'Роль hrm_psych не створено: у ролі мігратора немає CREATEROLE. Створіть її за інструкцією в deploy/README.md.';
            end;
          end if;

          select nspowner into owner_oid from pg_namespace where nspname = 'psych';

          revoke all on schema psych from public;
          revoke all on all tables in schema psych from public;
          revoke all on all sequences in schema psych from public;
          revoke all on all functions in schema psych from public;

          -- Усі інші ролі з будь-яким записом ACL у psych (схема, таблиці, колонки, функції): знімаємо все.
          for r in
            select distinct g.rolname from (
              select (aclexplode(n.nspacl)).grantee as grantee from pg_namespace n where n.nspname = 'psych' and n.nspacl is not null
              union all
              select (aclexplode(c.relacl)).grantee from pg_class c join pg_namespace n on n.oid = c.relnamespace
                where n.nspname = 'psych' and c.relacl is not null
              union all
              select (aclexplode(a.attacl)).grantee from pg_attribute a join pg_class c on c.oid = a.attrelid join pg_namespace n on n.oid = c.relnamespace
                where n.nspname = 'psych' and a.attacl is not null
              union all
              select (aclexplode(p.proacl)).grantee from pg_proc p join pg_namespace n on n.oid = p.pronamespace
                where n.nspname = 'psych' and p.proacl is not null
            ) a join pg_roles g on g.oid = a.grantee
            where g.oid <> owner_oid and g.rolname <> 'hrm_psych' and g.rolname <> current_user
          loop
            execute format('revoke all on schema psych from %I', r.rolname);
            execute format('revoke all on all tables in schema psych from %I', r.rolname);
            execute format('revoke all on all sequences in schema psych from %I', r.rolname);
            execute format('revoke all on all functions in schema psych from %I', r.rolname);
          end loop;

          if exists (select 1 from pg_roles where rolname = 'hrm_psych') then
            revoke all on all tables in schema psych from hrm_psych;
            revoke all on all sequences in schema psych from hrm_psych;
            revoke all on all functions in schema psych from hrm_psych;
            grant usage on schema psych to hrm_psych;
            grant select, insert, update, delete on all tables in schema psych to hrm_psych;
            grant usage, select, update on all sequences in schema psych to hrm_psych;
            for r in select c.relname from pg_class c join pg_namespace n on n.oid = c.relnamespace
                     where n.nspname = 'psych' and c.relkind in ('r', 'p') and c.relname in ('change_log', 'access_log') loop
              execute format('revoke all on psych.%I from hrm_psych', r.relname);
              execute format('grant select, insert on psych.%I to hrm_psych', r.relname);
            end loop;
            if to_regclass('psych.__ef_migrations_history') is not null then
              revoke all on psych.__ef_migrations_history from hrm_psych;
            end if;
            if to_regprocedure('psych.purge_logs(integer)') is not null then
              grant execute on function psych.purge_logs(integer) to hrm_psych;
            end if;
          end if;
        end $$;
        """);
}
