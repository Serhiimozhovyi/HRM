using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class DevelopmentEventsSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Розвиток персоналу, зріз 3 (ТЗ 8, TDD mandatory-training-cycle): тогл вимкнено (Local вмикає LocalSeeder), налаштування — як у TDD.
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:development.events')::uuid, 'development.events', '—', 'Обов''язкове навчання (ТЗ 8)', 'Зріз 3: види обов''язкового навчання з періодичністю й охопленням, річна потреба, навчальні групи, статуси, нагадування, факт, інструктажі, щомісячний звіт і дашборд. Потребує development. Вимкнено — ендпоінти 404, джоби нічого не роблять; дані лишаються.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:development.events.reminder-steps')::uuid, 'development.events.reminder-steps', '7d,1d,1h', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:development.events.fact-due-hours')::uuid, 'development.events.fact-due-hours', '24', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:development.events.monthly-report-hour')::uuid, 'development.events.monthly-report-hour', '8', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:development.events.participants-max')::uuid, 'development.events.participants-max', '500', now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.setting where key in ('development.events.reminder-steps', 'development.events.fact-due-hours', 'development.events.monthly-report-hour', 'development.events.participants-max');");
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key = 'development.events';");
        }
    }
}
