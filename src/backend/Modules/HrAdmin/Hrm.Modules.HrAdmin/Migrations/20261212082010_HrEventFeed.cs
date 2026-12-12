using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.HrAdmin.Migrations
{
    /// <inheritdoc />
    public partial class HrEventFeed : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "order_propagated_at",
                schema: "hradmin",
                table: "hr_event",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "signed_propagated_at",
                schema: "hradmin",
                table: "hr_event",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "source_attached_at",
                schema: "hradmin",
                table: "hr_event",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "source_order_ack_seen_at",
                schema: "hradmin",
                table: "hr_event",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "source_status",
                schema: "hradmin",
                table: "hr_event",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "source_synced_at",
                schema: "hradmin",
                table: "hr_event",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "order_propagated_at",
                schema: "hradmin",
                table: "hr_event");

            migrationBuilder.DropColumn(
                name: "signed_propagated_at",
                schema: "hradmin",
                table: "hr_event");

            migrationBuilder.DropColumn(
                name: "source_attached_at",
                schema: "hradmin",
                table: "hr_event");

            migrationBuilder.DropColumn(
                name: "source_order_ack_seen_at",
                schema: "hradmin",
                table: "hr_event");

            migrationBuilder.DropColumn(
                name: "source_status",
                schema: "hradmin",
                table: "hr_event");

            migrationBuilder.DropColumn(
                name: "source_synced_at",
                schema: "hradmin",
                table: "hr_event");
        }
    }
}
