using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Onboarding.Migrations
{
    /// <inheritdoc />
    public partial class ExitFromHrRequest : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "linked_request_id",
                schema: "onboard",
                table: "exit_case",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "linked_request_number",
                schema: "onboard",
                table: "exit_case",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "request_id",
                schema: "onboard",
                table: "exit_case",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_exit_case_request_id",
                schema: "onboard",
                table: "exit_case",
                column: "request_id",
                unique: true,
                filter: "request_id is not null");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_exit_case_request_id",
                schema: "onboard",
                table: "exit_case");

            migrationBuilder.DropColumn(
                name: "linked_request_id",
                schema: "onboard",
                table: "exit_case");

            migrationBuilder.DropColumn(
                name: "linked_request_number",
                schema: "onboard",
                table: "exit_case");

            migrationBuilder.DropColumn(
                name: "request_id",
                schema: "onboard",
                table: "exit_case");
        }
    }
}
