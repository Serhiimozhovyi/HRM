using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class OfferTogglePurpose : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"update settings.feature_toggle set purpose = 'Вмикає офер як окремий документ за заявкою кандидата: умови з версіями (посада, дата виходу, оклад, випробувальний строк, умови), погодження, лист кандидату й відповідь. Перевести на «Прийнятий» можна лише з прийнятим офером (вимикається для вакансії), а лист етапу «Офер» замінює лист погодженого оферу. Вимкнено — ендпоінти оферу 404, етапи працюють як раніше.' where key = 'recruiting.offer';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"update settings.feature_toggle set purpose = 'Вмикає офер як окремий документ за заявкою кандидата: умови з версіями (посада, дата виходу, оклад, випробувальний строк, умови), вкладка «Офер» у картці кандидата. Вимкнено — ендпоінти оферу 404, етап «офер» працює як раніше.' where key = 'recruiting.offer';");
        }
    }
}
