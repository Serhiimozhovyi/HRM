using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class DevelopmentToggles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Розвиток персоналу, зріз 1: тогли вимкнено за замовчуванням (у Local вмикає LocalSeeder), налаштування за замовчуванням.
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:development')::uuid, 'development', '—', 'Розвиток персоналу', 'Модуль розвитку: каталог курсів, «Моє навчання», навчання команди, призначення, імпорт файлу LMS, вхідні дії, джоби development-*, плитка кабінету.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:development.hr-requests')::uuid, 'development.hr-requests', '—', 'Запити HR на навчання', 'Передача погоджених запитів виду «навчання» адміністратору навчання. Потребує development і hr-requests.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:development.reminders')::uuid, 'development.reminders', '—', 'Нагадування про навчання', 'Листи й повідомлення працівникам про призначені курси й дедлайни, тижневий дайджест керівникам.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:development.lms-sync')::uuid, 'development.lms-sync', '—', 'Синхронізація з LMS', 'Джоби обміну через адаптер LMS з конфігурації: знімок каталогу, проходження, запис на курс.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:development.default-due-days')::uuid, 'development.default-due-days', '30', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:development.due-soon-days')::uuid, 'development.due-soon-days', '7', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:development.bulk-max')::uuid, 'development.bulk-max', '2000', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:development.team-recommend-max')::uuid, 'development.team-recommend-max', '50', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:development.request-days')::uuid, 'development.request-days', '5', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:development.lms.archive-max-rows')::uuid, 'development.lms.archive-max-rows', '20', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:development.lms.archive-max-percent')::uuid, 'development.lms.archive-max-percent', '10', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:development.lms.push-alert-after')::uuid, 'development.lms.push-alert-after', '5', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:development.retention-years-after-exit')::uuid, 'development.retention-years-after-exit', '3', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:development.cancelled-retention-days')::uuid, 'development.cancelled-retention-days', '365', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:development.exchange-retention-days')::uuid, 'development.exchange-retention-days', '365', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:development.request-retention-days')::uuid, 'development.request-retention-days', '1095', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:development.archived-course-retention-days')::uuid, 'development.archived-course-retention-days', '1095', now()) on conflict (key) do nothing;");

        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key in ('development','development.hr-requests','development.reminders','development.lms-sync');");
            migrationBuilder.Sql(@"delete from settings.setting where key in ('development.default-due-days','development.due-soon-days','development.bulk-max','development.team-recommend-max','development.request-days','development.lms.archive-max-rows','development.lms.archive-max-percent','development.lms.push-alert-after','development.retention-years-after-exit','development.cancelled-retention-days','development.exchange-retention-days','development.request-retention-days','development.archived-course-retention-days');");

        }
    }
}
