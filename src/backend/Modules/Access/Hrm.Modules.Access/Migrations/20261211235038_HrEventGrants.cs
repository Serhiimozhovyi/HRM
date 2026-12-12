using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Access.Migrations
{
    /// <inheritdoc />
    public partial class HrEventGrants : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Кадрові події (TDD hr-events-orders, «припущення — підтвердити», Q-204): журнал бачать hr_admin, hrbp і C&B; веде hr_admin;
            // оклад у пакеті для 1С (PR 3) — hr_admin і C&B.
            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code)
select r.id, g.code from access.role r
join (values
('hr_admin', 'hradmin.hr-event.read'),
('hr_admin', 'hradmin.hr-event.handle'),
('hr_admin', 'hradmin.hr-event.pay'),
('hrbp', 'hradmin.hr-event.read'),
('cnb', 'hradmin.hr-event.read'),
('cnb', 'hradmin.hr-event.pay')
) as g(role, code) on g.role = r.code
on conflict do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from access.role_permission where permission_code in ('hradmin.hr-event.read', 'hradmin.hr-event.handle', 'hradmin.hr-event.pay');");
        }
    }
}
