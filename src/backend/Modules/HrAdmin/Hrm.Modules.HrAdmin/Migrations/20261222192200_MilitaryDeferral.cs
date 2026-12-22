using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.HrAdmin.Migrations
{
    /// <inheritdoc />
    public partial class MilitaryDeferral : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "deferred",
                schema: "hradmin",
                table: "military_record",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateOnly>(
                name: "deferred_until",
                schema: "hradmin",
                table: "military_record",
                type: "date",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "deferred",
                schema: "hradmin",
                table: "military_record");

            migrationBuilder.DropColumn(
                name: "deferred_until",
                schema: "hradmin",
                table: "military_record");
        }
    }
}
