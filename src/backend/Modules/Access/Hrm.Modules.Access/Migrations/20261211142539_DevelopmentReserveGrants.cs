using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Access.Migrations
{
    /// <inheritdoc />
    public partial class DevelopmentReserveGrants : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Розвиток персоналу, зріз 2, PR 2: резерв читає керівник, веде HRBP і адміністратор навчання; hr_admin резерву не бачить («припущення — підтвердити», Q-178).
            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code)
select r.id, g.code from access.role r
join (values
('hiring_manager', 'development.reserve.read'),
('hrbp', 'development.reserve.manage'),
('learning_admin', 'development.reserve.manage')
) as g(role, code) on g.role = r.code
on conflict do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from access.role_permission where permission_code in ('development.reserve.read', 'development.reserve.manage');");
        }
    }
}
