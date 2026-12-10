using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Access.Migrations
{
    /// <inheritdoc />
    public partial class HrRequestGrants : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Запити керівника до HR (TDD manager-requests): гранти hradmin.request.* і processes.run.manage (припущення, Q-79, Q-80).
            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code)
select r.id, g.code from access.role r
join (values
('hiring_manager', 'hradmin.request.create'),
('hrbp', 'hradmin.request.create'),
('hiring_manager', 'hradmin.request.read'),
('hrbp', 'hradmin.request.read'),
('hr_admin', 'hradmin.request.read'),
('cnb', 'hradmin.request.read'),
('hr_admin', 'hradmin.request.handle'),
('hr_admin', 'hradmin.request.decide'),
('cnb', 'hradmin.request.decide-pay'),
('hr_admin', 'hradmin.request.decide-pay'),
('hrbp', 'hradmin.request.decide-development'),
('hr_admin', 'hradmin.request.decide-development'),
('hr_admin', 'processes.run.manage')
) as g(role, code) on g.role = r.code
on conflict do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

        }
    }
}
