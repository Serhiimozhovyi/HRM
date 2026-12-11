using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Access.Migrations
{
    /// <inheritdoc />
    public partial class VeteranRoles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Ветеранський напрям, зріз 1 (TDD veterans-support): нові ролі без користувачів і гранти veterans.* (припущення, Q-109, Q-59).
            // hr_admin, hrbp, hiring_manager, employee, military_* дозволів veterans.* не мають: супровід бачать лише координатор і керівник супроводу.
            migrationBuilder.Sql(@"insert into access.role (id, code, name, is_system, created_at) values (md5('access.role:veteran_coordinator')::uuid, 'veteran_coordinator', 'Координатор супроводу ветеранів', true, now()) on conflict (code) do nothing;");
            migrationBuilder.Sql(@"insert into access.role (id, code, name, is_system, created_at) values (md5('access.role:veteran_lead')::uuid, 'veteran_lead', 'Керівник супроводу ветеранів', true, now()) on conflict (code) do nothing;");
            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code)
select r.id, g.code from access.role r
join (values
('veteran_coordinator', 'access.me.read'),
('veteran_coordinator', 'notifications.read'),
('veteran_coordinator', 'org.department.read'),
('veteran_coordinator', 'veterans.case.read'),
('veteran_coordinator', 'veterans.case.write'),
('veteran_coordinator', 'veterans.case.reveal'),
('veteran_lead', 'access.me.read'),
('veteran_lead', 'notifications.read'),
('veteran_lead', 'org.department.read'),
('veteran_lead', 'veterans.case.read'),
('veteran_lead', 'veterans.case.write'),
('veteran_lead', 'veterans.case.reveal'),
('veteran_lead', 'veterans.case.assign')
) as g(role, code) on g.role = r.code
on conflict do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from access.role_assignment where role_id in (select id from access.role where code in ('veteran_coordinator', 'veteran_lead')); delete from access.role_permission where role_id in (select id from access.role where code in ('veteran_coordinator', 'veteran_lead')); delete from access.role where code in ('veteran_coordinator', 'veteran_lead');");
        }
    }
}
