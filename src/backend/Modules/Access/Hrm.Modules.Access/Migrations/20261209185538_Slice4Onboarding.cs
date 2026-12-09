using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Access.Migrations
{
    /// <inheritdoc />
    public partial class Slice4Onboarding : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"insert into access.role (id, code, name, is_system, created_at) values (md5('access.role:facilities')::uuid, 'facilities', 'Адміністративно-господарська служба', true, now()) on conflict (code) do nothing;");
            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code)
select r.id, g.code from access.role r
join (values
('hr_admin', 'onboarding.case.read'),
('hr_admin', 'onboarding.case.write'),
('hr_admin', 'onboarding.plan.edit'),
('hr_admin', 'onboarding.task.execute'),
('hr_admin', 'onboarding.task.complete'),
('hr_admin', 'onboarding.feedback.read'),
('hr_admin', 'onboarding.probation.ack'),
('hr_admin', 'onboarding.template.read'),
('hr_admin', 'onboarding.template.manage'),
('hr_admin', 'onboarding.checkpoint.respond'),
('hr_admin', 'files.read'),
('hrbp', 'onboarding.case.read'),
('hrbp', 'onboarding.feedback.read'),
('hrbp', 'onboarding.template.read'),
('hrbp', 'onboarding.checkpoint.respond'),
('recruiter', 'onboarding.case.read'),
('recruiter', 'onboarding.case.write'),
('hiring_manager', 'onboarding.case.read'),
('hiring_manager', 'onboarding.plan.edit'),
('hiring_manager', 'onboarding.task.approve'),
('hiring_manager', 'onboarding.probation.decide'),
('hiring_manager', 'onboarding.checkpoint.respond'),
('hiring_manager', 'onboarding.task.complete'),
('hiring_manager', 'files.read'),
('it_admin', 'onboarding.task.execute'),
('it_admin', 'onboarding.task.complete'),
('facilities', 'onboarding.task.execute'),
('facilities', 'onboarding.task.complete'),
('facilities', 'access.me.read'),
('facilities', 'notifications.read'),
('employee', 'onboarding.my-plan'),
('employee', 'onboarding.task.complete'),
('employee', 'onboarding.checkpoint.respond')
) as g(role, code) on g.role = r.code
on conflict do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from access.role_permission where permission_code like 'onboarding.%' or role_id = md5('access.role:facilities')::uuid; delete from access.role where code = 'facilities';");
        }
    }
}
