using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Access.Migrations
{
    /// <inheritdoc />
    public partial class SliceTwoGrants : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Нові дозволи зрізу 2 для сідованих ролей (TDD анкети). Ідемпотентно.
            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code)
select r.id, g.code from access.role r
join (values
('recruiter', 'portal.questionnaire.send'),
('recruiter', 'portal.questionnaire.status'),
('hiring_manager', 'portal.questionnaire.status'),
('hr_admin', 'portal.questionnaire.send'),
('hr_admin', 'portal.questionnaire.status'),
('hr_admin', 'portal.questionnaire.read'),
('hr_admin', 'portal.questionnaire.verify'),
('hr_admin', 'portal.questionnaire.export'),
('security', 'portal.questionnaire.security'),
('security', 'recruiting.security-check.write'),
('security', 'files.read')
) as g(role, code) on g.role = r.code
on conflict do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from access.role_permission where permission_code in ('portal.questionnaire.send', 'portal.questionnaire.status', 'portal.questionnaire.read', 'portal.questionnaire.verify', 'portal.questionnaire.export', 'portal.questionnaire.security', 'recruiting.security-check.write') or (permission_code = 'files.read' and role_id = md5('access.role:security')::uuid);");
        }
    }
}
