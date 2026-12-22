using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class FormerEmployeeToggle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:recruiting.former-employee')::uuid, 'recruiting.former-employee', 'Q-72', 'Колишній працівник серед кандидатів', 'Показує в картці кандидата, що він раніше працював у компанії (точний збіг email з копією 1С), без причини звільнення й рекомендації: рекрутер звертається до HRBP, а HRBP бачить посилання на справу звільнення. Кожен показ — у журналі доступу. Вимкнено до відповіді HR і юриста (Q-72).', false, now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key = 'recruiting.former-employee';");
        }
    }
}
