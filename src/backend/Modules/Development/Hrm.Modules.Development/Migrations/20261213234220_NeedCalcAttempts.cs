using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Development.Migrations
{
    /// <inheritdoc />
    public partial class NeedCalcAttempts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "attempts",
                schema: "develop",
                table: "need_calc",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "fail_reason",
                schema: "develop",
                table: "need_calc",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "started_at",
                schema: "develop",
                table: "need_calc",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ux_need_calc_running_all",
                schema: "develop",
                table: "need_calc",
                column: "year",
                unique: true,
                filter: "status = 'running' and course_id is null");

            migrationBuilder.CreateIndex(
                name: "ux_need_calc_running_course",
                schema: "develop",
                table: "need_calc",
                columns: new[] { "year", "course_id" },
                unique: true,
                filter: "status = 'running' and course_id is not null");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_need_calc_running_all",
                schema: "develop",
                table: "need_calc");

            migrationBuilder.DropIndex(
                name: "ux_need_calc_running_course",
                schema: "develop",
                table: "need_calc");

            migrationBuilder.DropColumn(
                name: "attempts",
                schema: "develop",
                table: "need_calc");

            migrationBuilder.DropColumn(
                name: "fail_reason",
                schema: "develop",
                table: "need_calc");

            migrationBuilder.DropColumn(
                name: "started_at",
                schema: "develop",
                table: "need_calc");
        }
    }
}
