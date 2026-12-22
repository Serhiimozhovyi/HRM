using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Recruiting.Migrations
{
    /// <inheritdoc />
    public partial class ReserveExitAndOfferSalary : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "reason",
                schema: "recruit",
                table: "reserve_entry",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "decline_kind",
                schema: "recruit",
                table: "offer",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "salary_set_at",
                schema: "recruit",
                table: "offer",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "salary_set_by",
                schema: "recruit",
                table: "offer",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "reason",
                schema: "recruit",
                table: "reserve_entry");

            migrationBuilder.DropColumn(
                name: "decline_kind",
                schema: "recruit",
                table: "offer");

            migrationBuilder.DropColumn(
                name: "salary_set_at",
                schema: "recruit",
                table: "offer");

            migrationBuilder.DropColumn(
                name: "salary_set_by",
                schema: "recruit",
                table: "offer");
        }
    }
}
