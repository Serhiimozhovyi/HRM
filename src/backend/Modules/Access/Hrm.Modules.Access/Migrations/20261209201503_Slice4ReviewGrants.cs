using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Access.Migrations
{
    /// <inheritdoc />
    public partial class Slice4ReviewGrants : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Рев'ю зрізу 4: кадрові дії зі справою — окремий дозвіл лише кадровика; кадровик погоджує пункти справи без керівника;
            // виконавці ролей завантажують файли своїх задач (решту файлів відсікає політика власника, як і раніше).
            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code)
select r.id, g.code from access.role r
join (values
('hr_admin', 'onboarding.case.manage'),
('hr_admin', 'onboarding.task.approve'),
('it_admin', 'files.read'),
('facilities', 'files.read')
) as g(role, code) on g.role = r.code
on conflict do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from access.role_permission rp using access.role r
where rp.role_id = r.id and (r.code, rp.permission_code) in (('hr_admin', 'onboarding.case.manage'), ('hr_admin', 'onboarding.task.approve'), ('it_admin', 'files.read'), ('facilities', 'files.read'));");
        }
    }
}
