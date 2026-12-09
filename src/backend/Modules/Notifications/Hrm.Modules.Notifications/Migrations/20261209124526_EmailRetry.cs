using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class EmailRetry : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_email_outbox_status",
                schema: "notify",
                table: "email_outbox");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "next_attempt_at",
                schema: "notify",
                table: "email_outbox",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_email_outbox_status_next_attempt_at",
                schema: "notify",
                table: "email_outbox",
                columns: new[] { "status", "next_attempt_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_email_outbox_status_next_attempt_at",
                schema: "notify",
                table: "email_outbox");

            migrationBuilder.DropColumn(
                name: "next_attempt_at",
                schema: "notify",
                table: "email_outbox");

            migrationBuilder.CreateIndex(
                name: "ix_email_outbox_status",
                schema: "notify",
                table: "email_outbox",
                column: "status");
        }
    }
}
