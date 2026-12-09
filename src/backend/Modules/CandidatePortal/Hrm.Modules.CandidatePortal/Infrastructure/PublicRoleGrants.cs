using Hrm.Platform.Persistence;

namespace Hrm.Modules.CandidatePortal.Infrastructure;

/// <summary>
/// Роль БД публічного хоста <c>hrm_public</c> (SDR-0001, п. 1). Скрипт виконує Hrm.Migrator при кожному запуску:
/// <list type="bullet">
/// <item>створює роль без входу, якщо її немає й роль мігратора має CREATEROLE (вхід і пароль вмикає DBA, див. deploy/README.md);</item>
/// <item>знімає всі гранти в схемі portal (зокрема з <c>__ef_migrations_history</c>) і default privileges, потім видає матрицю
/// явно по таблицях: portal — робочі таблиці; files.file — лише рядки CandidatePortal (RLS); settings — читання тоглів і
/// налаштувань; platform.outbox_message і audit.change_log — лише insert;</item>
/// <item>рядки files.file для hrm_public обмежує restrictive-політикою RLS <c>owner_module = 'CandidatePortal'</c>.</item>
/// </list>
/// Жодних recruit, org, access, notify, psych.
/// </summary>
internal static class PublicRoleGrants
{
    public const string Role = "hrm_public";

    public static DatabaseGrants Script { get; } = new("hrm_public", """
        do $$ begin
          if not exists (select 1 from pg_roles where rolname = 'hrm_public') then
            begin
              create role hrm_public nologin;
            exception when insufficient_privilege then
              raise notice 'Роль hrm_public не створено: у ролі мігратора немає CREATEROLE. Створіть її за інструкцією в deploy/README.md.';
            end;
          end if;

          if exists (select 1 from pg_roles where rolname = 'hrm_public') then
            revoke all on all tables in schema portal from hrm_public;
            alter default privileges in schema portal revoke all on tables from hrm_public;
            revoke all on all tables in schema files from hrm_public;
            revoke all on all tables in schema settings from hrm_public;

            grant usage on schema portal, files, settings, platform, audit to hrm_public;
            grant select, insert, update on portal.questionnaire, portal.form_link, portal.otp, portal.session,
              portal.questionnaire_document, portal.outgoing_email to hrm_public;
            grant delete on portal.session, portal.otp, portal.questionnaire_document to hrm_public;
            grant select, insert, delete on files.file to hrm_public;
            grant select on settings.feature_toggle, settings.setting to hrm_public;
            grant insert on platform.outbox_message to hrm_public;
            grant insert on audit.change_log to hrm_public;

            if not exists (select 1 from pg_policies where schemaname = 'files' and tablename = 'file' and policyname = 'file_hrm_public_candidate_portal') then
              create policy file_hrm_public_candidate_portal on files.file as restrictive to hrm_public
                using (owner_module = 'CandidatePortal') with check (owner_module = 'CandidatePortal');
            end if;
          end if;
        end $$;
        """);
}
