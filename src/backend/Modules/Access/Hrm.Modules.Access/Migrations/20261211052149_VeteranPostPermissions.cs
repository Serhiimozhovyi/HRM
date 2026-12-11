using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Access.Migrations
{
    /// <inheritdoc />
    public partial class VeteranPostPermissions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Ветеранський напрям, PR 3: дописи погоджують координатор і керівник супроводу; джерела й ручний запуск моніторингу — лише керівник.
            // hr_admin, hrbp, hiring_manager, employee, military_* дозволів veterans.post.review і veterans.monitoring.manage не мають.
            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code)
select r.id, 'veterans.post.review' from access.role r where r.code in ('veteran_coordinator', 'veteran_lead')
on conflict do nothing;");
            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code)
select r.id, 'veterans.monitoring.manage' from access.role r where r.code = 'veteran_lead'
on conflict do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from access.role_permission where permission_code in ('veterans.post.review', 'veterans.monitoring.manage');");
        }
    }
}
