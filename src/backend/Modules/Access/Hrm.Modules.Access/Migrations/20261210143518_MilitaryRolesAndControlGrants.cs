using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Access.Migrations
{
    /// <inheritdoc />
    public partial class MilitaryRolesAndControlGrants : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Кадрові строки, військовий облік і нічна перевірка даних (TDD hr-deadlines-military, ADR-0017): нові ролі без користувачів
            // і гранти hradmin.deadline.*, hradmin.data-check.*, hradmin.military.* (припущення, Q-89, Q-90). hr_admin дозволів
            // hradmin.military.* не має.
            migrationBuilder.Sql(@"insert into access.role (id, code, name, is_system, created_at) values (md5('access.role:military_clerk')::uuid, 'military_clerk', 'Військово-обліковий стіл', true, now()) on conflict (code) do nothing;");
            migrationBuilder.Sql(@"insert into access.role (id, code, name, is_system, created_at) values (md5('access.role:military_lead')::uuid, 'military_lead', 'Відповідальний за військовий облік', true, now()) on conflict (code) do nothing;");
            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code)
select r.id, g.code from access.role r
join (values
('military_clerk', 'access.me.read'),
('military_clerk', 'notifications.read'),
('military_clerk', 'org.department.read'),
('military_clerk', 'hradmin.military.read'),
('military_clerk', 'hradmin.military.handle'),
('military_clerk', 'hradmin.military.import'),
('military_lead', 'access.me.read'),
('military_lead', 'notifications.read'),
('military_lead', 'org.department.read'),
('military_lead', 'hradmin.military.read'),
('military_lead', 'hradmin.military.handle'),
('military_lead', 'hradmin.military.escalation'),
('hr_admin', 'hradmin.deadline.handle'),
('hr_admin', 'hradmin.data-check.handle'),
('hr_admin', 'hradmin.data-check.run'),
('hiring_manager', 'hradmin.deadline.notice'),
('hrbp', 'hradmin.deadline.notice'),
('cnb', 'hradmin.data-check.pay')
) as g(role, code) on g.role = r.code
on conflict do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from access.role_permission where permission_code in ('hradmin.deadline.handle', 'hradmin.deadline.notice', 'hradmin.data-check.handle', 'hradmin.data-check.pay', 'hradmin.data-check.run', 'hradmin.military.read', 'hradmin.military.handle', 'hradmin.military.import', 'hradmin.military.escalation');");
            migrationBuilder.Sql(@"delete from access.role_assignment where role_id in (select id from access.role where code in ('military_clerk', 'military_lead')); delete from access.role_permission where role_id in (select id from access.role where code in ('military_clerk', 'military_lead')); delete from access.role where code in ('military_clerk', 'military_lead');");
        }
    }
}
