using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Access.Migrations
{
    /// <inheritdoc />
    public partial class AssessmentGrants : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Розвиток персоналу, зріз 4 (ADR-0029): сесії ведуть ті самі ролі, що й резерв; керівник бачить результати області без коментарів (припущення, Q-181).
            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code)
select r.id, g.code from access.role r
join (values
('learning_admin', 'development.assessment.manage'),
('hrbp', 'development.assessment.manage'),
('hiring_manager', 'development.assessment.read')
) as g(role, code) on g.role = r.code
on conflict do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Лише видані тут гранти.
            migrationBuilder.Sql(@"delete from access.role_permission rp
using access.role r, (values
('learning_admin', 'development.assessment.manage'),
('hrbp', 'development.assessment.manage'),
('hiring_manager', 'development.assessment.read')
) as g(role, code)
where rp.role_id = r.id and r.code = g.role and rp.permission_code = g.code;");
        }
    }
}
