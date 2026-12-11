using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class DevelopmentRulesSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Розвиток персоналу, зріз 2, PR 1 (TDD rules-reserve-idp): тогл вимкнено (Local вмикає LocalSeeder), налаштування — як у коді.
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:development.rules')::uuid, 'development.rules', '—', 'Програми й правила автопризначення', 'Програми навчання, правила «прийом / переведення / керівник → курс або програма», події тригерів і їх застосування, вхідна дія утриманого проходу. Потребує development.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:development.rules.hire-lookback-days')::uuid, 'development.rules.hire-lookback-days', '60', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:development.rules.confirm-above')::uuid, 'development.rules.confirm-above', '50', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:development.rules.manager-categories')::uuid, 'development.rules.manager-categories', '', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:development.rules.trigger-retention-days')::uuid, 'development.rules.trigger-retention-days', '365', now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.setting where key in ('development.rules.hire-lookback-days', 'development.rules.confirm-above', 'development.rules.manager-categories', 'development.rules.trigger-retention-days');");
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key = 'development.rules';");
        }
    }
}
