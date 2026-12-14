using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class OfferToggle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Офер кандидату (TDD offer-approval, PR 1): вимкнено за замовчуванням (Local вмикає LocalSeeder).
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:recruiting.offer')::uuid, 'recruiting.offer', '—', 'Офер кандидату', 'Вмикає офер як окремий документ за заявкою кандидата: умови з версіями (посада, дата виходу, оклад, випробувальний строк, умови), вкладка «Офер» у картці кандидата. Вимкнено — ендпоінти оферу 404, етап «офер» працює як раніше.', false, now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key = 'recruiting.offer';");
        }
    }
}
