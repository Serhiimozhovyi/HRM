using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.HrAdmin.Migrations
{
    /// <inheritdoc />
    public partial class TrainingFulfilment : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "handover",
                schema: "hradmin",
                table: "hr_request",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "handover_at",
                schema: "hradmin",
                table: "hr_request",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "handover_attempts",
                schema: "hradmin",
                table: "hr_request",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            // Навчання виконує відділ розвитку, коли тогли development і development.hr-requests увімкнені; інакше — кадровик (як раніше).
            migrationBuilder.Sql("update hradmin.request_type set fulfilment = 'development' where code = 'training';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("update hradmin.request_type set fulfilment = 'manual' where code = 'training';");

            migrationBuilder.DropColumn(
                name: "handover",
                schema: "hradmin",
                table: "hr_request");

            migrationBuilder.DropColumn(
                name: "handover_at",
                schema: "hradmin",
                table: "hr_request");

            migrationBuilder.DropColumn(
                name: "handover_attempts",
                schema: "hradmin",
                table: "hr_request");
        }
    }
}
