using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Onboarding.Migrations
{
    /// <inheritdoc />
    public partial class OnboardingReviewFixes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "effects",
                schema: "onboard",
                table: "probation_decision",
                type: "jsonb",
                nullable: false,
                defaultValueSql: "'{}'::jsonb");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "revoked_at",
                schema: "onboard",
                table: "probation_decision",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "revoked_by",
                schema: "onboard",
                table: "probation_decision",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "effects",
                schema: "onboard",
                table: "probation_decision");

            migrationBuilder.DropColumn(
                name: "revoked_at",
                schema: "onboard",
                table: "probation_decision");

            migrationBuilder.DropColumn(
                name: "revoked_by",
                schema: "onboard",
                table: "probation_decision");
        }
    }
}
