using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Access.Migrations
{
    /// <inheritdoc />
    public partial class DevelopmentIdpGrants : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Розвиток персоналу, зріз 2, PR 3: ІПР веде керівник, HRBP і адміністратор навчання в області; hr_admin ІПР не бачить («припущення — підтвердити», Q-180).
            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code)
select r.id, g.code from access.role r
join (values
('hiring_manager', 'development.idp.manage'),
('hrbp', 'development.idp.manage'),
('learning_admin', 'development.idp.manage')
) as g(role, code) on g.role = r.code
on conflict do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Лише видані тут гранти: права, які адміністратор видав іншим ролям уручну, лишаються.
            migrationBuilder.Sql(@"delete from access.role_permission rp
using access.role r, (values
('hiring_manager', 'development.idp.manage'),
('hrbp', 'development.idp.manage'),
('learning_admin', 'development.idp.manage')
) as g(role, code)
where rp.role_id = r.id and r.code = g.role and rp.permission_code = g.code;");
        }
    }
}
