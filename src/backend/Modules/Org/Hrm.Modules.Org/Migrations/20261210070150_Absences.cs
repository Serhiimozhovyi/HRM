using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Org.Migrations
{
    /// <inheritdoc />
    public partial class Absences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "dataset",
                schema: "org",
                table: "import_run",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "structure");

            migrationBuilder.AddColumn<DateOnly>(
                name: "contract_end_date",
                schema: "org",
                table: "employment",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "probation_end_date",
                schema: "org",
                table: "employment",
                type: "date",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "absence",
                schema: "org",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    employment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    person_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    planned = table.Column<bool>(type: "boolean", nullable: false),
                    start_date = table.Column<DateOnly>(type: "date", nullable: false),
                    end_date = table.Column<DateOnly>(type: "date", nullable: false),
                    import_id = table.Column<Guid>(type: "uuid", nullable: false),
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
                    table.PrimaryKey("pk_absence", x => x.id);
                    table.ForeignKey(
                        name: "fk_absence_employment_employment_id",
                        column: x => x.employment_id,
                        principalSchema: "org",
                        principalTable: "employment",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_absence_person_person_id",
                        column: x => x.person_id,
                        principalSchema: "org",
                        principalTable: "person",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "vacation_balance",
                schema: "org",
                columns: table => new
                {
                    employment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    as_of = table.Column<DateOnly>(type: "date", nullable: false),
                    annual_days_left = table.Column<decimal>(type: "numeric(6,2)", precision: 6, scale: 2, nullable: false),
                    import_id = table.Column<Guid>(type: "uuid", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_vacation_balance", x => x.employment_id);
                    table.ForeignKey(
                        name: "fk_vacation_balance_employment_employment_id",
                        column: x => x.employment_id,
                        principalSchema: "org",
                        principalTable: "employment",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_absence_employment_id",
                schema: "org",
                table: "absence",
                column: "employment_id");

            migrationBuilder.CreateIndex(
                name: "ix_absence_person_id",
                schema: "org",
                table: "absence",
                column: "person_id");

            migrationBuilder.CreateIndex(
                name: "ix_absence_source_ext_ref",
                schema: "org",
                table: "absence",
                columns: new[] { "source", "ext_ref" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_absence_start_date_end_date",
                schema: "org",
                table: "absence",
                columns: new[] { "start_date", "end_date" });

            migrationBuilder.CreateIndex(
                name: "ix_vacation_balance_source",
                schema: "org",
                table: "vacation_balance",
                column: "source");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "absence",
                schema: "org");

            migrationBuilder.DropTable(
                name: "vacation_balance",
                schema: "org");

            migrationBuilder.DropColumn(
                name: "dataset",
                schema: "org",
                table: "import_run");

            migrationBuilder.DropColumn(
                name: "contract_end_date",
                schema: "org",
                table: "employment");

            migrationBuilder.DropColumn(
                name: "probation_end_date",
                schema: "org",
                table: "employment");
        }
    }
}
