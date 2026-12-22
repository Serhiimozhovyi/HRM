using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class ReserveProposalsToggle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Правила для резерву й наставників (БВ-4): лише пропозиції координатору, тож увімкнено (Q-368).
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:development.reserve-proposals')::uuid, 'development.reserve-proposals', '—', 'Пропозиції навчання для резерву й наставників', 'Правила «людину внесено до кадрового резерву» і «людина стала наставником наступника» пропонують координатору курс або програму. Сам HRM нічого не призначає й людині не повідомляє. Потребує development.rules і development.reserve. Вимкнено — таких правил не створити, пропозицій немає, рішення лишаються.', true, now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key = 'development.reserve-proposals';");
        }
    }
}
