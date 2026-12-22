using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Development.Migrations
{
    /// <inheritdoc />
    public partial class MonthlyReportFiles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "file_key",
                schema: "develop",
                table: "monthly_report");

            migrationBuilder.AddColumn<bool>(
                name: "corrected",
                schema: "develop",
                table: "monthly_report",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "monthly_report_change",
                schema: "develop",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    month = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_monthly_report_change", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "monthly_report_file",
                schema: "develop",
                columns: table => new
                {
                    report_id = table.Column<Guid>(type: "uuid", nullable: false),
                    content = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_monthly_report_file", x => x.report_id);
                    table.ForeignKey(
                        name: "fk_monthly_report_file_monthly_report_report_id",
                        column: x => x.report_id,
                        principalSchema: "develop",
                        principalTable: "monthly_report",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_monthly_report_change_month",
                schema: "develop",
                table: "monthly_report_change",
                column: "month");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "monthly_report_change",
                schema: "develop");

            migrationBuilder.DropTable(
                name: "monthly_report_file",
                schema: "develop");

            migrationBuilder.DropColumn(
                name: "corrected",
                schema: "develop",
                table: "monthly_report");

            migrationBuilder.AddColumn<string>(
                name: "file_key",
                schema: "develop",
                table: "monthly_report",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");
        }
    }
}
