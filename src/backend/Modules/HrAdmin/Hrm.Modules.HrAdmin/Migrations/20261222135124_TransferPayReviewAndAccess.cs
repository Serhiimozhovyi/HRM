using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.HrAdmin.Migrations
{
    /// <inheritdoc />
    public partial class TransferPayReviewAndAccess : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "pay_review",
                schema: "hradmin",
                table: "hr_request",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "pay_review_at",
                schema: "hradmin",
                table: "hr_request",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "pay_review_by",
                schema: "hradmin",
                table: "hr_request",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "pay_review_comment",
                schema: "hradmin",
                table: "hr_request",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "access_done_at",
                schema: "hradmin",
                table: "hr_event",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "access_done_by",
                schema: "hradmin",
                table: "hr_event",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "access_due_on",
                schema: "hradmin",
                table: "hr_event",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "access_status",
                schema: "hradmin",
                table: "hr_event",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_hr_event_access_status_access_due_on",
                schema: "hradmin",
                table: "hr_event",
                columns: new[] { "access_status", "access_due_on" },
                filter: "access_status is not null");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_hr_event_access_status_access_due_on",
                schema: "hradmin",
                table: "hr_event");

            migrationBuilder.DropColumn(
                name: "pay_review",
                schema: "hradmin",
                table: "hr_request");

            migrationBuilder.DropColumn(
                name: "pay_review_at",
                schema: "hradmin",
                table: "hr_request");

            migrationBuilder.DropColumn(
                name: "pay_review_by",
                schema: "hradmin",
                table: "hr_request");

            migrationBuilder.DropColumn(
                name: "pay_review_comment",
                schema: "hradmin",
                table: "hr_request");

            migrationBuilder.DropColumn(
                name: "access_done_at",
                schema: "hradmin",
                table: "hr_event");

            migrationBuilder.DropColumn(
                name: "access_done_by",
                schema: "hradmin",
                table: "hr_event");

            migrationBuilder.DropColumn(
                name: "access_due_on",
                schema: "hradmin",
                table: "hr_event");

            migrationBuilder.DropColumn(
                name: "access_status",
                schema: "hradmin",
                table: "hr_event");
        }
    }
}
