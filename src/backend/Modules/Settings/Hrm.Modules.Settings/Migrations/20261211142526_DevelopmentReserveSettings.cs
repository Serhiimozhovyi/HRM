using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class DevelopmentReserveSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Розвиток персоналу, зріз 2, PR 2 (TDD rules-reserve-idp): тогл резерву вимкнено (Local вмикає LocalSeeder), налаштування — як у коді.
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:development.reserve')::uuid, 'development.reserve', '—', 'Кадровий резерв', 'Ключові посади, номінації наступників з готовністю, наставник (запис для HR), перегляди готовності, автозакриття номінацій і вхідна дія перегляду. Резервісту й наставнику нічого не надсилається.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:development.reserve.max-successors')::uuid, 'development.reserve.max-successors', '5', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:development.reserve.review-months')::uuid, 'development.reserve.review-months', '12', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:development.reserve.review-notice-days')::uuid, 'development.reserve.review-notice-days', '14', now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.setting where key in ('development.reserve.max-successors', 'development.reserve.review-months', 'development.reserve.review-notice-days');");
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key = 'development.reserve';");
        }
    }
}
