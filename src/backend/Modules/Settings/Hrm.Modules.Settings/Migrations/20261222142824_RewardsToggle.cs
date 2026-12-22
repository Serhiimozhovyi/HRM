using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class RewardsToggle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:comp.rewards')::uuid, 'comp.rewards', 'БВ-10', 'Ваша загальна винагорода', 'Щорічне повідомлення працівнику: C&B переглядає й надсилає, працівник бачить своє на сторінці «Моя винагорода». Потребує comp і comp.salary. Вимкнено, поки дані про оклади тестові, а тексти не погодив HR (Q-365).', false, now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key = 'comp.rewards';");
        }
    }
}
