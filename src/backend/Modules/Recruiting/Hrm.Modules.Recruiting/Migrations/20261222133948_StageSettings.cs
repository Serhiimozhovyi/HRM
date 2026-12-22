using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Recruiting.Migrations
{
    /// <inheritdoc />
    public partial class StageSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "letter_template",
                schema: "recruit",
                table: "pipeline_stage",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);
            // Лист, закріплений за етапом, лишається і тоді, коли його вимкнено (БВ-10).
            migrationBuilder.Sql("update recruit.pipeline_stage set letter_template = candidate_template;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "letter_template",
                schema: "recruit",
                table: "pipeline_stage");
        }
    }
}
