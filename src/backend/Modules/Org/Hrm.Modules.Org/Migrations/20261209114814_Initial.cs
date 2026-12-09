using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Org.Migrations
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "org");

            migrationBuilder.CreateTable(
                name: "enterprise",
                schema: "org",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    edrpou = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    source = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ext_ref = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_enterprise", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "person",
                schema: "org",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    last_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    first_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    middle_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    email = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    tax_id = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    source = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ext_ref = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_person", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "position",
                schema: "org",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    category = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    source = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ext_ref = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_position", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "department",
                schema: "org",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    enterprise_id = table.Column<Guid>(type: "uuid", nullable: false),
                    parent_id = table.Column<Guid>(type: "uuid", nullable: true),
                    name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    path = table.Column<string>(type: "text", nullable: false),
                    head_person_id = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    source = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ext_ref = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_department", x => x.id);
                    table.ForeignKey(
                        name: "fk_department_department_parent_id",
                        column: x => x.parent_id,
                        principalSchema: "org",
                        principalTable: "department",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_department_enterprise_enterprise_id",
                        column: x => x.enterprise_id,
                        principalSchema: "org",
                        principalTable: "enterprise",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_department_people_head_person_id",
                        column: x => x.head_person_id,
                        principalSchema: "org",
                        principalTable: "person",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "staffing_unit",
                schema: "org",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    department_id = table.Column<Guid>(type: "uuid", nullable: false),
                    position_id = table.Column<Guid>(type: "uuid", nullable: false),
                    rate = table.Column<decimal>(type: "numeric(6,2)", precision: 6, scale: 2, nullable: false),
                    salary = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    source = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ext_ref = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_staffing_unit", x => x.id);
                    table.ForeignKey(
                        name: "fk_staffing_unit_department_department_id",
                        column: x => x.department_id,
                        principalSchema: "org",
                        principalTable: "department",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_staffing_unit_position_position_id",
                        column: x => x.position_id,
                        principalSchema: "org",
                        principalTable: "position",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "employment",
                schema: "org",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    person_id = table.Column<Guid>(type: "uuid", nullable: false),
                    staffing_unit_id = table.Column<Guid>(type: "uuid", nullable: false),
                    fte = table.Column<decimal>(type: "numeric(4,2)", precision: 4, scale: 2, nullable: false),
                    start_date = table.Column<DateOnly>(type: "date", nullable: false),
                    end_date = table.Column<DateOnly>(type: "date", nullable: true),
                    salary = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: true),
                    manager_person_id = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    source = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ext_ref = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_employment", x => x.id);
                    table.ForeignKey(
                        name: "fk_employment_person_manager_person_id",
                        column: x => x.manager_person_id,
                        principalSchema: "org",
                        principalTable: "person",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_employment_person_person_id",
                        column: x => x.person_id,
                        principalSchema: "org",
                        principalTable: "person",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_employment_staffing_unit_staffing_unit_id",
                        column: x => x.staffing_unit_id,
                        principalSchema: "org",
                        principalTable: "staffing_unit",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_department_enterprise_id",
                schema: "org",
                table: "department",
                column: "enterprise_id");

            migrationBuilder.CreateIndex(
                name: "ix_department_head_person_id",
                schema: "org",
                table: "department",
                column: "head_person_id");

            migrationBuilder.CreateIndex(
                name: "ix_department_parent_id",
                schema: "org",
                table: "department",
                column: "parent_id");

            migrationBuilder.CreateIndex(
                name: "ix_department_path",
                schema: "org",
                table: "department",
                column: "path");

            migrationBuilder.CreateIndex(
                name: "ix_department_source_ext_ref",
                schema: "org",
                table: "department",
                columns: new[] { "source", "ext_ref" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_employment_manager_person_id",
                schema: "org",
                table: "employment",
                column: "manager_person_id");

            migrationBuilder.CreateIndex(
                name: "ix_employment_person_id",
                schema: "org",
                table: "employment",
                column: "person_id");

            migrationBuilder.CreateIndex(
                name: "ix_employment_source_ext_ref",
                schema: "org",
                table: "employment",
                columns: new[] { "source", "ext_ref" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_employment_staffing_unit_id",
                schema: "org",
                table: "employment",
                column: "staffing_unit_id");

            migrationBuilder.CreateIndex(
                name: "ix_enterprise_source_ext_ref",
                schema: "org",
                table: "enterprise",
                columns: new[] { "source", "ext_ref" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_person_source_ext_ref",
                schema: "org",
                table: "person",
                columns: new[] { "source", "ext_ref" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_position_source_ext_ref",
                schema: "org",
                table: "position",
                columns: new[] { "source", "ext_ref" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_staffing_unit_department_id",
                schema: "org",
                table: "staffing_unit",
                column: "department_id");

            migrationBuilder.CreateIndex(
                name: "ix_staffing_unit_position_id",
                schema: "org",
                table: "staffing_unit",
                column: "position_id");

            migrationBuilder.CreateIndex(
                name: "ix_staffing_unit_source_ext_ref",
                schema: "org",
                table: "staffing_unit",
                columns: new[] { "source", "ext_ref" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "employment",
                schema: "org");

            migrationBuilder.DropTable(
                name: "staffing_unit",
                schema: "org");

            migrationBuilder.DropTable(
                name: "department",
                schema: "org");

            migrationBuilder.DropTable(
                name: "position",
                schema: "org");

            migrationBuilder.DropTable(
                name: "enterprise",
                schema: "org");

            migrationBuilder.DropTable(
                name: "person",
                schema: "org");
        }
    }
}
