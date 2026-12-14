using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Recruiting.Migrations
{
    /// <inheritdoc />
    public partial class AdvertSalaryRange : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "advert_salary_max",
                schema: "recruit",
                table: "requisition",
                type: "numeric(12,2)",
                precision: 12,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "advert_salary_min",
                schema: "recruit",
                table: "requisition",
                type: "numeric(12,2)",
                precision: 12,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "advert_salary_note",
                schema: "recruit",
                table: "requisition",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "advert_salary_max",
                schema: "recruit",
                table: "requisition");

            migrationBuilder.DropColumn(
                name: "advert_salary_min",
                schema: "recruit",
                table: "requisition");

            migrationBuilder.DropColumn(
                name: "advert_salary_note",
                schema: "recruit",
                table: "requisition");
        }
    }
}
