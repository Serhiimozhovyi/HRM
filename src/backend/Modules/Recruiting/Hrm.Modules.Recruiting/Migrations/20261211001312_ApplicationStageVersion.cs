using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Recruiting.Migrations
{
    /// <summary>
    /// <c>recruit.application.stage_version</c> — версія етапу найму для клієнта (<c>moveApplication.version</c>) замість <c>xmin</c>: росте
    /// лише при зміні етапу чи статусу (рев'ю PR 2, TDD «API для інтерфейсу найму»).
    /// </summary>
    public partial class ApplicationStageVersion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "stage_version",
                schema: "recruit",
                table: "application",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            // Наявні найми: версія = кількість переходів (вхід на перший етап, переходи, зняття). Значення лише має рости далі.
            migrationBuilder.Sql("""
                update recruit.application a
                set stage_version = coalesce((select count(*) from recruit.stage_transition t where t.application_id = a.id), 0);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "stage_version",
                schema: "recruit",
                table: "application");
        }
    }
}
