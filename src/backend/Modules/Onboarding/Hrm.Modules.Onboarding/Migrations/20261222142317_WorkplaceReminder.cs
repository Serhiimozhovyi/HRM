using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Onboarding.Migrations
{
    /// <inheritdoc />
    public partial class WorkplaceReminder : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "workplace_reminded_for",
                schema: "onboard",
                table: "onboarding_case",
                type: "date",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "workplace_reminded_for",
                schema: "onboard",
                table: "onboarding_case");
        }
    }
}
