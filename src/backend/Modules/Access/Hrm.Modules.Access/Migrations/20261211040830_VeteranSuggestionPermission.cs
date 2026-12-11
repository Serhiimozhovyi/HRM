using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Access.Migrations
{
    /// <inheritdoc />
    public partial class VeteranSuggestionPermission : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Ветеранський напрям, PR 2 (ADR-0020): підказки з військового обліку бачать і обробляють лише координатор і керівник супроводу.
            // hr_admin, hrbp, hiring_manager, employee, military_* дозволу veterans.suggestion.handle не мають.
            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code)
select r.id, 'veterans.suggestion.handle' from access.role r where r.code in ('veteran_coordinator', 'veteran_lead')
on conflict do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from access.role_permission where permission_code = 'veterans.suggestion.handle';");
        }
    }
}
