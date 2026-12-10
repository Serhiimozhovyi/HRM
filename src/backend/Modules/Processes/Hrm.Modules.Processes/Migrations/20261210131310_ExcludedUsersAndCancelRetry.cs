using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Processes.Migrations
{
    /// <inheritdoc />
    public partial class ExcludedUsersAndCancelRetry : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "cancel_requested_at",
                schema: "proc",
                table: "process_run",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid[]>(
                name: "excluded_user_ids",
                schema: "proc",
                table: "process_run",
                type: "uuid[]",
                nullable: false,
                defaultValue: new Guid[0]);

            migrationBuilder.CreateIndex(
                name: "ix_process_run_completed_at",
                schema: "proc",
                table: "process_run",
                column: "completed_at",
                filter: "completed_at is not null");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_process_run_completed_at",
                schema: "proc",
                table: "process_run");

            migrationBuilder.DropColumn(
                name: "cancel_requested_at",
                schema: "proc",
                table: "process_run");

            migrationBuilder.DropColumn(
                name: "excluded_user_ids",
                schema: "proc",
                table: "process_run");
        }
    }
}
