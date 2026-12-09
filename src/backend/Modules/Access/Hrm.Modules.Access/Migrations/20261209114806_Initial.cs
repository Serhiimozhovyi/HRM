using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Access.Migrations
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "access");

            migrationBuilder.CreateTable(
                name: "role",
                schema: "access",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    is_system = table.Column<bool>(type: "boolean", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_role", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "user",
                schema: "access",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    keycloak_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    email = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    employee_id = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_user", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "role_permission",
                schema: "access",
                columns: table => new
                {
                    role_id = table.Column<Guid>(type: "uuid", nullable: false),
                    permission_code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_role_permission", x => new { x.role_id, x.permission_code });
                    table.ForeignKey(
                        name: "fk_role_permission_role_role_id",
                        column: x => x.role_id,
                        principalSchema: "access",
                        principalTable: "role",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "role_assignment",
                schema: "access",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    role_id = table.Column<Guid>(type: "uuid", nullable: false),
                    scope = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    root_department_id = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_role_assignment", x => x.id);
                    table.ForeignKey(
                        name: "fk_role_assignment_role_role_id",
                        column: x => x.role_id,
                        principalSchema: "access",
                        principalTable: "role",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_role_assignment_user_user_id",
                        column: x => x.user_id,
                        principalSchema: "access",
                        principalTable: "user",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_role_code",
                schema: "access",
                table: "role",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_role_assignment_role_id",
                schema: "access",
                table: "role_assignment",
                column: "role_id");

            migrationBuilder.CreateIndex(
                name: "ix_role_assignment_user_id",
                schema: "access",
                table: "role_assignment",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_user_keycloak_id",
                schema: "access",
                table: "user",
                column: "keycloak_id",
                unique: true);

            // -- Базові ролі (ТЗ §12 + психолог і C&B) і їхні дозволи. Ідемпотентно; редагуються в адмінці.

            migrationBuilder.Sql(@"insert into access.role (id, code, name, is_system, created_at) values (md5('access.role:recruiter')::uuid, 'recruiter', 'Рекрутер', true, now()) on conflict (code) do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:recruiter')::uuid, 'access.me.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:recruiter')::uuid, 'org.department.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:recruiter')::uuid, 'org.staffing-unit.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:recruiter')::uuid, 'recruiting.requisition.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:recruiter')::uuid, 'recruiting.vacancy.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:recruiter')::uuid, 'notifications.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role (id, code, name, is_system, created_at) values (md5('access.role:hiring_manager')::uuid, 'hiring_manager', 'Керівник, що наймає', true, now()) on conflict (code) do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:hiring_manager')::uuid, 'access.me.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:hiring_manager')::uuid, 'org.department.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:hiring_manager')::uuid, 'org.staffing-unit.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:hiring_manager')::uuid, 'recruiting.requisition.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:hiring_manager')::uuid, 'recruiting.requisition.create') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:hiring_manager')::uuid, 'recruiting.requisition.submit') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:hiring_manager')::uuid, 'recruiting.vacancy.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:hiring_manager')::uuid, 'notifications.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role (id, code, name, is_system, created_at) values (md5('access.role:hrbp')::uuid, 'hrbp', 'HR Business Partner', true, now()) on conflict (code) do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:hrbp')::uuid, 'access.me.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:hrbp')::uuid, 'org.department.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:hrbp')::uuid, 'org.staffing-unit.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:hrbp')::uuid, 'recruiting.requisition.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:hrbp')::uuid, 'recruiting.requisition.create') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:hrbp')::uuid, 'recruiting.requisition.submit') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:hrbp')::uuid, 'recruiting.vacancy.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:hrbp')::uuid, 'notifications.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role (id, code, name, is_system, created_at) values (md5('access.role:security')::uuid, 'security', 'Служба безпеки', true, now()) on conflict (code) do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:security')::uuid, 'access.me.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:security')::uuid, 'recruiting.requisition.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:security')::uuid, 'recruiting.vacancy.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:security')::uuid, 'notifications.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role (id, code, name, is_system, created_at) values (md5('access.role:hr_admin')::uuid, 'hr_admin', 'HR Admin', true, now()) on conflict (code) do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:hr_admin')::uuid, 'access.me.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:hr_admin')::uuid, 'org.department.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:hr_admin')::uuid, 'org.staffing-unit.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:hr_admin')::uuid, 'org.import') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:hr_admin')::uuid, 'recruiting.requisition.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:hr_admin')::uuid, 'recruiting.requisition.create') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:hr_admin')::uuid, 'recruiting.requisition.submit') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:hr_admin')::uuid, 'recruiting.requisition.approve') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:hr_admin')::uuid, 'recruiting.vacancy.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:hr_admin')::uuid, 'access.role.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:hr_admin')::uuid, 'access.assignment.write') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:hr_admin')::uuid, 'audit.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:hr_admin')::uuid, 'settings.toggle.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:hr_admin')::uuid, 'notifications.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role (id, code, name, is_system, created_at) values (md5('access.role:it_admin')::uuid, 'it_admin', 'IT / адміністратор', true, now()) on conflict (code) do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:it_admin')::uuid, 'access.me.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:it_admin')::uuid, 'org.department.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:it_admin')::uuid, 'access.role.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:it_admin')::uuid, 'access.assignment.write') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:it_admin')::uuid, 'audit.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:it_admin')::uuid, 'settings.toggle.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:it_admin')::uuid, 'settings.toggle.write') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:it_admin')::uuid, 'notifications.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role (id, code, name, is_system, created_at) values (md5('access.role:employee')::uuid, 'employee', 'Працівник', true, now()) on conflict (code) do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:employee')::uuid, 'access.me.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:employee')::uuid, 'notifications.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role (id, code, name, is_system, created_at) values (md5('access.role:psychologist')::uuid, 'psychologist', 'Психолог', true, now()) on conflict (code) do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:psychologist')::uuid, 'access.me.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:psychologist')::uuid, 'notifications.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role (id, code, name, is_system, created_at) values (md5('access.role:cnb')::uuid, 'cnb', 'C&B (компенсації та пільги)', true, now()) on conflict (code) do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:cnb')::uuid, 'access.me.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:cnb')::uuid, 'org.department.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:cnb')::uuid, 'org.staffing-unit.read') on conflict do nothing;");

            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code) values (md5('access.role:cnb')::uuid, 'notifications.read') on conflict do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "role_assignment",
                schema: "access");

            migrationBuilder.DropTable(
                name: "role_permission",
                schema: "access");

            migrationBuilder.DropTable(
                name: "user",
                schema: "access");

            migrationBuilder.DropTable(
                name: "role",
                schema: "access");
        }
    }
}
