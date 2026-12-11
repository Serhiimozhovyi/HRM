using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Access.Migrations
{
    /// <inheritdoc />
    public partial class CompensationAlertsGrants : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // HR-метрики, PR 2 (TDD hr-metrics-payroll, «Права й ролі», припущення — підтвердити, Q-162). Алерти — hr_admin і hrbp (алерти підприємства
            // бачить лише область «все» чи «підприємство»); алерт окладів, імпорт діапазонів, статистика й поіменний список — cnb. hiring_manager comp.* не отримує (Q-55).
            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code)
select r.id, g.code from access.role r
join (values
('hr_admin', 'reports.alert.read'),
('hr_admin', 'reports.alert.handle'),
('hrbp', 'reports.alert.read'),
('hrbp', 'reports.alert.handle'),
('cnb', 'reports.alert.pay'),
('cnb', 'comp.import'),
('cnb', 'comp.salary.stats'),
('cnb', 'comp.salary.read')
) as g(role, code) on g.role = r.code
on conflict do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from access.role_permission where permission_code in ('reports.alert.read', 'reports.alert.handle', 'reports.alert.pay',
'comp.import', 'comp.salary.stats', 'comp.salary.read');");
        }
    }
}
