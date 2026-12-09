using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Access.Migrations
{
    /// <inheritdoc />
    public partial class SliceOneGrants : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Нові дозволи зрізу 1 для сідованих ролей. Ідемпотентно; security/psychologist кандидатів поки не бачать.
            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code)
select r.id, g.code from access.role r
join (values
('recruiter', 'recruiting.candidate.read'),
('recruiter', 'recruiting.candidate.write'),
('recruiter', 'recruiting.candidate.merge'),
('recruiter', 'recruiting.application.move'),
('recruiter', 'recruiting.scorecard.write'),
('recruiter', 'recruiting.publication.write'),
('recruiter', 'files.read'),
('hiring_manager', 'recruiting.candidate.read'),
('hiring_manager', 'recruiting.scorecard.write'),
('hiring_manager', 'recruiting.decision.write'),
('hiring_manager', 'files.read'),
('hrbp', 'recruiting.candidate.read'),
('hrbp', 'recruiting.scorecard.write'),
('hrbp', 'files.read'),
('hr_admin', 'recruiting.candidate.read'),
('hr_admin', 'recruiting.candidate.write'),
('hr_admin', 'recruiting.candidate.merge'),
('hr_admin', 'recruiting.application.move'),
('hr_admin', 'recruiting.scorecard.write'),
('hr_admin', 'recruiting.decision.write'),
('hr_admin', 'recruiting.publication.write'),
('hr_admin', 'files.read')
) as g(role, code) on g.role = r.code
on conflict do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from access.role_permission where permission_code in ('files.read', 'recruiting.application.move', 'recruiting.candidate.merge', 'recruiting.candidate.read', 'recruiting.candidate.write', 'recruiting.decision.write', 'recruiting.publication.write', 'recruiting.scorecard.write');");
        }
    }
}
