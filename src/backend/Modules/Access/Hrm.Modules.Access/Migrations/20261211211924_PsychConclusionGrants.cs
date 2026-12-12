using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Access.Migrations
{
    /// <inheritdoc />
    public partial class PsychConclusionGrants : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Психологія, зріз 2, PR 2 (ADR-0024): висновок психолога в карті найму бачать рекрутер і керівник, що наймає («припущення — підтвердити», Q-195).
            // Дозвіл ізольований: адміністратор не додасть його іншій ролі в редакторі матриці, гранти змінює лише міграція. hrbp, security, hr_admin не отримують.
            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code)
select r.id, g.code from access.role r
join (values
('recruiter', 'recruiting.psych-conclusion.read'),
('hiring_manager', 'recruiting.psych-conclusion.read')
) as g(role, code) on g.role = r.code
on conflict do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from access.role_permission rp
using access.role r, (values
('recruiter', 'recruiting.psych-conclusion.read'),
('hiring_manager', 'recruiting.psych-conclusion.read')
) as g(role, code)
where rp.role_id = r.id and r.code = g.role and rp.permission_code = g.code;");
        }
    }
}
