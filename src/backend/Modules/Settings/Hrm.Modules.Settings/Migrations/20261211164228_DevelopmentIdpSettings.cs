using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class DevelopmentIdpSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Розвиток персоналу, зріз 2, PR 3 (TDD rules-reserve-idp): тогл ІПР вимкнено (Local вмикає LocalSeeder), налаштування — як у коді.
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:development.idp')::uuid, 'development.idp', '—', 'Індивідуальні плани розвитку', 'ІПР працівника: цілі й дії, активація, ознайомлення й повторне ознайомлення після змін, перегляди з вхідною дією власнику, закриття з коментарем, «Мій план розвитку», повідомлення ІПР.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:development.idp.review-months')::uuid, 'development.idp.review-months', '3', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:development.idp.review-notice-days')::uuid, 'development.idp.review-notice-days', '7', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:development.idp.max-goals')::uuid, 'development.idp.max-goals', '10', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:development.idp.max-actions-per-goal')::uuid, 'development.idp.max-actions-per-goal', '10', now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.setting where key in ('development.idp.review-months', 'development.idp.review-notice-days', 'development.idp.max-goals', 'development.idp.max-actions-per-goal');");
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key = 'development.idp';");
        }
    }
}
