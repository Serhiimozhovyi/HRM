using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Access.Migrations
{
    /// <inheritdoc />
    public partial class ManagerCabinetGrants : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Кабінет керівника, зріз 1: числа області (manager.cabinet.read) і поіменний склад (manager.team.read).
            // Область береться з призначення ролі; кабінет доступу не розширює (перетин з дозволами модулів-джерел).
            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code)
select r.id, g.code from access.role r
join (values
('hiring_manager', 'manager.cabinet.read'),
('hiring_manager', 'manager.team.read'),
('hrbp', 'manager.cabinet.read'),
('hrbp', 'manager.team.read'),
('hr_admin', 'manager.cabinet.read'),
('hr_admin', 'manager.team.read')
) as g(role, code) on g.role = r.code
on conflict do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from access.role_permission where permission_code in ('manager.cabinet.read', 'manager.team.read');");
        }
    }
}
