using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.CandidatePortal.Migrations
{
    /// <inheritdoc />
    public partial class QuestionnaireClosureAndLinkLimits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "closed_at",
                schema: "portal",
                table: "questionnaire",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "future_person_conflict",
                schema: "portal",
                table: "questionnaire",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "failed_otp_attempts",
                schema: "portal",
                table: "form_link",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateIndex(
                name: "ix_questionnaire_closed_at",
                schema: "portal",
                table: "questionnaire",
                column: "closed_at",
                filter: "purged_at is null and hired_at is null");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_questionnaire_closed_at",
                schema: "portal",
                table: "questionnaire");

            migrationBuilder.DropColumn(
                name: "closed_at",
                schema: "portal",
                table: "questionnaire");

            migrationBuilder.DropColumn(
                name: "future_person_conflict",
                schema: "portal",
                table: "questionnaire");

            migrationBuilder.DropColumn(
                name: "failed_otp_attempts",
                schema: "portal",
                table: "form_link");
        }
    }
}
