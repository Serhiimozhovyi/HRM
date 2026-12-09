using Hrm.Platform.Persistence;

namespace Hrm.Modules.Psychology.Infrastructure;

/// <summary>
/// Роль БД <c>hrm_psych</c> (SDR-0001, ADR-0014): права лише у схемі <c>psych</c>. Скрипт виконує Hrm.Migrator після міграцій
/// при кожному запуску: створює роль без входу (якщо немає й дозволено), знімає все з PUBLIC і чужих ролей у схемі, видає DML
/// на таблиці, крім журналів (<c>change_log</c>, <c>access_log</c> — лише <c>select, insert</c>), закриває
/// <c>__ef_migrations_history</c> і дає <c>execute</c> на <c>psych.purge_logs</c>. Нічого поза <c>psych</c> не видається.
/// </summary>
internal static class PsychRoleGrants
{
    public const string Role = "hrm_psych";

    public static DatabaseGrants Script { get; } = new(Role, """
        do $$
        declare r record;
        begin
          if not exists (select 1 from pg_roles where rolname = 'hrm_psych') then
            begin
              create role hrm_psych nologin;
            exception when insufficient_privilege then
              raise notice 'Роль hrm_psych не створено: у ролі мігратора немає CREATEROLE. Створіть її за інструкцією в deploy/README.md.';
            end;
          end if;

          revoke all on schema psych from public;
          revoke all on all tables in schema psych from public;
          revoke all on all functions in schema psych from public;
          alter default privileges in schema psych revoke all on tables from public;
          alter default privileges in schema psych revoke execute on functions from public;
          if exists (select 1 from pg_roles where rolname = 'hrm_app') then
            revoke all on schema psych from hrm_app;
            revoke all on all tables in schema psych from hrm_app;
            revoke all on all sequences in schema psych from hrm_app;
            revoke all on all functions in schema psych from hrm_app;
          end if;
          if exists (select 1 from pg_roles where rolname = 'hrm_public') then
            revoke all on schema psych from hrm_public;
            revoke all on all tables in schema psych from hrm_public;
          end if;

          if exists (select 1 from pg_roles where rolname = 'hrm_psych') then
            revoke all on all tables in schema psych from hrm_psych;
            revoke all on all sequences in schema psych from hrm_psych;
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
