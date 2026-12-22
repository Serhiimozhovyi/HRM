using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class SalaryCheckToggle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:hr-requests.salary-check')::uuid, 'hr-requests.salary-check', 'БВ-3', 'Перевірка нового окладу', 'У запиті на зміну окладу HR і C&B бачать, чи новий оклад у межах діапазону посади й чи вміститься він у бюджет ФОП підрозділу. Лише попередження: рішення не блокує. Діапазон потребує comp.salary, бюджет — comp.payroll. Вимкнено — перевірки не видно.', true, now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key = 'hr-requests.salary-check';");
        }
    }
}
