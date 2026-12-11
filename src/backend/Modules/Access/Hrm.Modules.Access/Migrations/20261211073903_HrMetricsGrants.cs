using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Access.Migrations
{
    /// <inheritdoc />
    public partial class HrMetricsGrants : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // HR-метрики, PR 1 (TDD hr-metrics-payroll, «Права й ролі», припущення — підтвердити, Q-162). Військові лічильники — лише military_lead
            // (рівень підприємства перевіряє Reports: область «все» або «підприємство»); ручна перебудова знімків — hr_admin.
            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code)
select r.id, g.code from access.role r
join (values
('hr_admin', 'reports.metrics.read'),
('hrbp', 'reports.metrics.read'),
('cnb', 'reports.metrics.read'),
('hiring_manager', 'reports.metrics.read'),
('hr_admin', 'reports.metrics.exits'),
('hrbp', 'reports.metrics.exits'),
('hr_admin', 'reports.metrics.absence'),
('hrbp', 'reports.metrics.absence'),
('military_lead', 'reports.metrics.military'),
('hr_admin', 'reports.snapshot.manage')
) as g(role, code) on g.role = r.code
on conflict do nothing;");

        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from access.role_permission where permission_code in ('reports.metrics.read', 'reports.metrics.exits', 'reports.metrics.absence',
'reports.metrics.military', 'reports.snapshot.manage');");

        }
    }
}
