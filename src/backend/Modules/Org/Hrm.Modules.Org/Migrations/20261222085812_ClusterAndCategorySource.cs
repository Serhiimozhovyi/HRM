using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Org.Migrations
{
    /// <inheritdoc />
    public partial class ClusterAndCategorySource : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "category_source",
                schema: "org",
                table: "position",
                type: "character varying(8)",
                maxLength: 8,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "cluster",
                schema: "org",
                table: "enterprise",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "cluster_source",
                schema: "org",
                table: "enterprise",
                type: "character varying(8)",
                maxLength: 8,
                nullable: true);

            // Наявні категорії прийшли лише з імпорту: позначаємо їх як значення 1С, щоб екран не дав переписати їх уручну (Q-291).
            migrationBuilder.Sql("update org.position set category_source = '1c' where category is not null;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "category_source",
                schema: "org",
                table: "position");

            migrationBuilder.DropColumn(
                name: "cluster",
                schema: "org",
                table: "enterprise");

            migrationBuilder.DropColumn(
                name: "cluster_source",
                schema: "org",
                table: "enterprise");
        }
    }
}
