using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Recruiting.Migrations
{
    /// <inheritdoc />
    public partial class InterviewCalendar : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "calendar_event_id",
                schema: "recruit",
                table: "interview",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "calendar_status",
                schema: "recruit",
                table: "interview",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "calendar_event_id",
                schema: "recruit",
                table: "interview");

            migrationBuilder.DropColumn(
                name: "calendar_status",
                schema: "recruit",
                table: "interview");
        }
    }
}
