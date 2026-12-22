using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class AssessmentSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Розвиток персоналу, зріз 4: тогл вимкнено (Local вмикає LocalSeeder), налаштування — як значення за замовчуванням у коді.
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:development.assessment')::uuid, 'development.assessment', '—', 'Оцінка 360', 'Зріз 4: моделі компетенцій, оціночні сесії, анкети оцінювачів (анонімні для колег і підлеглих), результати, висновок і показ працівнику. Потребує development. Вимкнено — ендпоінти 404, вхідних і повідомлень немає, збір не завершується автоматично; дані лишаються.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:development.assessment.min-group')::uuid, 'development.assessment.min-group', '3', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:development.assessment.remind-days')::uuid, 'development.assessment.remind-days', '3', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:development.assessment.retention-years')::uuid, 'development.assessment.retention-years', '3', now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.setting where key in ('development.assessment.min-group', 'development.assessment.remind-days', 'development.assessment.retention-years');");
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key = 'development.assessment';");
        }
    }
}
