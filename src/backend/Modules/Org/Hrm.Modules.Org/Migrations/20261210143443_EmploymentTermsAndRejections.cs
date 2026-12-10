using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Org.Migrations
{
    /// <inheritdoc />
    public partial class EmploymentTermsAndRejections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "employment_term",
                schema: "org",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    employment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    person_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    start_date = table.Column<DateOnly>(type: "date", nullable: true),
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
                    table.PrimaryKey("pk_employment_term", x => x.id);
                    table.ForeignKey(
                        name: "fk_employment_term_employment_employment_id",
                        column: x => x.employment_id,
                        principalSchema: "org",
                        principalTable: "employment",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_employment_term_person_person_id",
                        column: x => x.person_id,
                        principalSchema: "org",
                        principalTable: "person",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "import_rejection",
                schema: "org",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    source = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    dataset = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    import_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sheet = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    row = table.Column<int>(type: "integer", nullable: false),
                    ext_ref = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    staffing_unit_ext_ref = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_import_rejection", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_employment_term_employment_id",
                schema: "org",
                table: "employment_term",
                column: "employment_id");

            migrationBuilder.CreateIndex(
                name: "ix_employment_term_end_date",
                schema: "org",
                table: "employment_term",
                column: "end_date");

            migrationBuilder.CreateIndex(
                name: "ix_employment_term_person_id",
                schema: "org",
                table: "employment_term",
                column: "person_id");

            migrationBuilder.CreateIndex(
                name: "ix_employment_term_source_ext_ref",
                schema: "org",
                table: "employment_term",
                columns: new[] { "source", "ext_ref" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_import_rejection_source_dataset",
                schema: "org",
                table: "import_rejection",
                columns: new[] { "source", "dataset" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "employment_term",
                schema: "org");

            migrationBuilder.DropTable(
                name: "import_rejection",
                schema: "org");
        }
    }
}
