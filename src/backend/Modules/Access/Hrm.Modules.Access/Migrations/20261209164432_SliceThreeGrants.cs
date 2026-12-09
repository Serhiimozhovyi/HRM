using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Access.Migrations
{
    /// <inheritdoc />
    public partial class SliceThreeGrants : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Дозволи зрізу 3 для сідованих ролей (TDD AI в рекрутингу). Ідемпотентно.
            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code)
select r.id, g.code from access.role r
join (values
('recruiter', 'recruiting.ai.request'),
('recruiter', 'recruiting.shortlist.write'),
('recruiter', 'recruiting.interview-questions.write'),
('recruiter', 'ai.task.view'),
('hiring_manager', 'recruiting.interview-questions.write'),
('hiring_manager', 'ai.task.view'),
('hr_admin', 'recruiting.ai.request'),
('hr_admin', 'recruiting.shortlist.write'),
('hr_admin', 'recruiting.interview-questions.write'),
('hr_admin', 'ai.task.view'),
('hr_admin', 'ai.task.read'),
('hr_admin', 'ai.agent-client.manage'),
('hr_admin', 'ai.tool-log.read')
) as g(role, code) on g.role = r.code
on conflict do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from access.role_permission where permission_code in ('ai.agent-client.manage', 'ai.task.read', 'ai.task.view', 'ai.tool-log.read', 'recruiting.ai.request', 'recruiting.interview-questions.write', 'recruiting.shortlist.write');");
        }
    }
}
