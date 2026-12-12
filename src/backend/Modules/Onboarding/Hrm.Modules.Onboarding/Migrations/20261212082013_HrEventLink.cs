using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Onboarding.Migrations
{
    /// <inheritdoc />
    public partial class HrEventLink : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "hr_event_id",
                schema: "onboard",
                table: "onboarding_case",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "hr_event_done_at",
                schema: "onboard",
                table: "exit_case",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "hr_event_id",
                schema: "onboard",
                table: "exit_case",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "order_ack_hr_event_id",
                schema: "onboard",
                table: "exit_case",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "hr_event_id",
                schema: "onboard",
                table: "onboarding_case");

            migrationBuilder.DropColumn(
                name: "hr_event_done_at",
                schema: "onboard",
                table: "exit_case");

            migrationBuilder.DropColumn(
                name: "hr_event_id",
                schema: "onboard",
                table: "exit_case");

            migrationBuilder.DropColumn(
                name: "order_ack_hr_event_id",
                schema: "onboard",
                table: "exit_case");
        }
    }
}
