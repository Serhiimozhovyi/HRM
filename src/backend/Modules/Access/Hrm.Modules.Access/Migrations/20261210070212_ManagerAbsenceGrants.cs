using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Access.Migrations
{
    /// <inheritdoc />
    public partial class ManagerAbsenceGrants : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Кабінет керівника, зріз 2: відсутності команди (вид і дати, графік відпусток, залишки). Окремий дозвіл, бо вид «лікарняний»
            // стосується здоров'я (Q-58): клієнт може не видавати його лінійним керівникам. Область — з призначення ролі, як у зрізі 1.
            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code)
select r.id, g.code from access.role r
join (values
('hiring_manager', 'manager.absence.read'),
('hrbp', 'manager.absence.read'),
('hr_admin', 'manager.absence.read')
) as g(role, code) on g.role = r.code
on conflict do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from access.role_permission where permission_code = 'manager.absence.read';");
        }
    }
}
