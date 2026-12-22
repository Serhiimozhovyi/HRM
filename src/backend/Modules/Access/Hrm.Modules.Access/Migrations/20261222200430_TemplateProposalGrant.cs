using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Access.Migrations
{
    /// <inheritdoc />
    public partial class TemplateProposalGrant : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code)
select r.id, 'onboarding.template.propose' from access.role r where r.code = 'hiring_manager'
on conflict do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from access.role_permission rp using access.role r
where rp.role_id = r.id and r.code = 'hiring_manager' and rp.permission_code = 'onboarding.template.propose';");
        }
    }
}
