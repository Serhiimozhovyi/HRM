using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Access.Migrations
{
    /// <inheritdoc />
    public partial class AssignmentIntegrity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "is_active",
                schema: "access",
                table: "user",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.CreateIndex(
                name: "ix_role_assignment_user_id_role_id_scope_root_department_id",
                schema: "access",
                table: "role_assignment",
                columns: new[] { "user_id", "role_id", "scope", "root_department_id" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            // Окремий дозвіл на перегляд журналу всіх модулів і на оклади в штатному розкладі.
            migrationBuilder.Sql(@"update access.role_permission set permission_code = 'audit.read.all' where permission_code = 'audit.read';
insert into access.role_permission (role_id, permission_code)
select r.id, p.code from access.role r
join (values ('hr_admin', 'org.salary.read'), ('cnb', 'org.salary.read'), ('hiring_manager', 'org.salary.read')) as p(role, code)
  on p.role = r.code
on conflict do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from access.role_permission where permission_code = 'org.salary.read';
update access.role_permission set permission_code = 'audit.read' where permission_code = 'audit.read.all';");

            migrationBuilder.DropIndex(
                name: "ix_role_assignment_user_id_role_id_scope_root_department_id",
                schema: "access",
                table: "role_assignment");

            migrationBuilder.DropColumn(
                name: "is_active",
                schema: "access",
                table: "user");
        }
    }
}
