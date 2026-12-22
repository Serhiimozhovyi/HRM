using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Reports.Migrations
{
    /// <inheritdoc />
    public partial class MetricGaps : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "active_fte",
                schema: "reports",
                table: "staffing_month",
                type: "numeric(8,2)",
                precision: 8,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "held_fte",
                schema: "reports",
                table: "staffing_month",
                type: "numeric(8,2)",
                precision: 8,
                scale: 2,
                nullable: false,
                defaultValue: 0m);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "active_fte",
                schema: "reports",
                table: "staffing_month");

            migrationBuilder.DropColumn(
                name: "held_fte",
                schema: "reports",
                table: "staffing_month");
        }
    }
}
