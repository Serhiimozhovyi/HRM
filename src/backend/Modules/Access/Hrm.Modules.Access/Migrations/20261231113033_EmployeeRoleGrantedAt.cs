using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Access.Migrations
{
    /// <inheritdoc />
    public partial class EmployeeRoleGrantedAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "employee_role_granted_at",
                schema: "access",
                table: "user",
                type: "timestamp with time zone",
                nullable: true);

            // Наявні облікові записи не чіпаємо: їхні ролі вже вирішив адміністратор.
            migrationBuilder.Sql("""update access."user" set employee_role_granted_at = now();""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "employee_role_granted_at",
                schema: "access",
                table: "user");
        }
    }
}
