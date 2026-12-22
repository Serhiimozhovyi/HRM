using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Org.Migrations
{
    /// <inheritdoc />
    public partial class OvertimeAndPositionDetails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "function_name",
                schema: "org",
                table: "position",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "grade",
                schema: "org",
                table: "position",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "overtime_import",
                schema: "org",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    source = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    dry_run = table.Column<bool>(type: "boolean", nullable: false),
                    applied = table.Column<bool>(type: "boolean", nullable: false),
                    months = table.Column<DateOnly[]>(type: "date[]", nullable: false),
                    rows = table.Column<int>(type: "integer", nullable: false),
                    people = table.Column<int>(type: "integer", nullable: false),
                    rejected = table.Column<int>(type: "integer", nullable: false),
                    errors = table.Column<string>(type: "jsonb", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_overtime_import", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "overtime_month",
                schema: "org",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    source = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    employment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    person_id = table.Column<Guid>(type: "uuid", nullable: false),
                    month = table.Column<DateOnly>(type: "date", nullable: false),
                    hours = table.Column<decimal>(type: "numeric(6,2)", precision: 6, scale: 2, nullable: false),
                    import_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_overtime_month", x => x.id);
                    table.ForeignKey(
                        name: "fk_overtime_month_employment_employment_id",
                        column: x => x.employment_id,
                        principalSchema: "org",
                        principalTable: "employment",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_overtime_month_person_person_id",
                        column: x => x.person_id,
                        principalSchema: "org",
                        principalTable: "person",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_overtime_import_started_at",
                schema: "org",
                table: "overtime_import",
                column: "started_at");

            migrationBuilder.CreateIndex(
                name: "ix_overtime_month_employment_id_month",
                schema: "org",
                table: "overtime_month",
                columns: new[] { "employment_id", "month" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_overtime_month_month",
                schema: "org",
                table: "overtime_month",
                column: "month");

            migrationBuilder.CreateIndex(
                name: "ix_overtime_month_person_id",
                schema: "org",
                table: "overtime_month",
                column: "person_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "overtime_import",
                schema: "org");

            migrationBuilder.DropTable(
                name: "overtime_month",
                schema: "org");

            migrationBuilder.DropColumn(
                name: "function_name",
                schema: "org",
                table: "position");

            migrationBuilder.DropColumn(
                name: "grade",
                schema: "org",
                table: "position");
        }
    }
}
