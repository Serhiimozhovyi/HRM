using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Org.Migrations
{
    /// <inheritdoc />
    public partial class MetricDimensions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "function",
                schema: "org",
                table: "position",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "segment",
                schema: "org",
                table: "enterprise",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "employment_type",
                schema: "org",
                table: "employment",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "exit_basis",
                schema: "org",
                table: "employment",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "function",
                schema: "org",
                table: "position");

            migrationBuilder.DropColumn(
                name: "segment",
                schema: "org",
                table: "enterprise");

            migrationBuilder.DropColumn(
                name: "employment_type",
                schema: "org",
                table: "employment");

            migrationBuilder.DropColumn(
                name: "exit_basis",
                schema: "org",
                table: "employment");
        }
    }
}
