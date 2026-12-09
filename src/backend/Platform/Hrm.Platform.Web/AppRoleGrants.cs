using Hrm.Platform.Persistence;

namespace Hrm.Platform.Web;

/// <summary>
/// Платформний скрипт грантів ролі застосунку <c>hrm_app</c> (Hrm.Web, Hrm.Worker; SDR-0001, п. 1; ADR-0014). Hrm.Migrator
/// виконує його після міграцій при кожному запуску. Схеми модулів не перелічені в коді: скрипт обходить усі схеми БД, окрім
/// системних, <c>public</c> та ізольованих (<see cref="IsolatedSchemaRole"/>, напр. <c>psych</c>), тож модуль, доданий іншою
/// гілкою (напр. <c>onboard</c>), отримує гранти без змін тут. Права: DML на таблицях, <c>usage, select, update</c> на послідовностях;
/// <c>audit.*</c> — лише <c>select, insert</c>; <c>__ef_migrations_history</c> — нічого. Роль створюється без входу, якщо її немає
/// і є CREATEROLE (інакше її створює DBA, deploy/README.md).
/// </summary>
public static class AppRoleGrants
{
    public static DatabaseGrants Create(IEnumerable<IsolatedSchemaRole> isolated)
    {
        // Імена схем — константи модулів у коді (не ввід); лапки ' у них неможливі, але екрануємо.
        var list = string.Join(", ", isolated.Select(i => $"'{i.Schema.Replace("'", "''")}'").DefaultIfEmpty("''"));
        return new DatabaseGrants("hrm_app", $$"""
            do $body$
            declare
              s text;
              t record;
              isolated text[] := array[{{list}}];
            begin
              if not exists (select 1 from pg_roles where rolname = 'hrm_app') then
                begin
                  create role hrm_app nologin;
                exception when insufficient_privilege then
                  raise notice 'Роль hrm_app не створено: у ролі мігратора немає CREATEROLE. Створіть її за інструкцією в deploy/README.md.';
                end;
              end if;
              if not exists (select 1 from pg_roles where rolname = 'hrm_app') then
                return;
              end if;

              for s in select nspname from pg_namespace
                       where nspname not like 'pg\_%' and nspname not in ('information_schema', 'public') loop
                if s = any (isolated) then
                  execute format('revoke all on all tables in schema %I from hrm_app', s);
                  execute format('revoke all on all sequences in schema %I from hrm_app', s);
                  execute format('revoke all on schema %I from hrm_app', s);
                else
                  execute format('grant usage on schema %I to hrm_app', s);
                  execute format('grant select, insert, update, delete on all tables in schema %I to hrm_app', s);
                  execute format('grant usage, select, update on all sequences in schema %I to hrm_app', s);
                end if;
              end loop;

              for t in select n.nspname, c.relname from pg_class c join pg_namespace n on n.oid = c.relnamespace
                       where c.relkind in ('r', 'p') and n.nspname not like 'pg\_%' and n.nspname <> 'information_schema'
                         and c.relname = '__ef_migrations_history' loop
                execute format('revoke all on %I.%I from hrm_app', t.nspname, t.relname);
              end loop;

              for t in select n.nspname, c.relname from pg_class c join pg_namespace n on n.oid = c.relnamespace
                       where c.relkind in ('r', 'p') and n.nspname = 'audit' loop
                execute format('revoke all on %I.%I from hrm_app', t.nspname, t.relname);
                execute format('grant select, insert on %I.%I to hrm_app', t.nspname, t.relname);
              end loop;
            end $body$;
            """);
    }
}
