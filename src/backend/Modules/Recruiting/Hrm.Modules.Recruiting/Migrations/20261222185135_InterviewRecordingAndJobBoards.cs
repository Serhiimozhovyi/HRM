using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Recruiting.Migrations
{
    /// <inheritdoc />
    public partial class InterviewRecordingAndJobBoards : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "url",
                schema: "recruit",
                table: "vacancy_publication",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(1000)",
                oldMaxLength: 1000);

            migrationBuilder.AddColumn<int>(
                name: "attempts",
                schema: "recruit",
                table: "vacancy_publication",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "closed_at",
                schema: "recruit",
                table: "vacancy_publication",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "error",
                schema: "recruit",
                table: "vacancy_publication",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "external_id",
                schema: "recruit",
                table: "vacancy_publication",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "next_attempt_at",
                schema: "recruit",
                table: "vacancy_publication",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "site_code",
                schema: "recruit",
                table: "vacancy_publication",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "status",
                schema: "recruit",
                table: "vacancy_publication",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "manual");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "synced_at",
                schema: "recruit",
                table: "vacancy_publication",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "text",
                schema: "recruit",
                table: "vacancy_publication",
                type: "character varying(20000)",
                maxLength: 20000,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "interview_recording",
                schema: "recruit",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    interview_id = table.Column<Guid>(type: "uuid", nullable: false),
                    consent = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    consent_on = table.Column<DateOnly>(type: "date", nullable: false),
                    consent_method = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    consent_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    file_id = table.Column<Guid>(type: "uuid", nullable: true),
                    file_source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    transcript = table.Column<string>(type: "character varying(100000)", maxLength: 100000, nullable: true),
                    content_since = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    erase_reason = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    erased_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_interview_recording", x => x.id);
                    table.CheckConstraint("ck_interview_recording_consent", "consent = 'given' or (file_id is null and transcript is null) or (erase_reason is not null and erased_at is null)");
                    table.ForeignKey(
                        name: "fk_interview_recording_interview_interview_id",
                        column: x => x.interview_id,
                        principalSchema: "recruit",
                        principalTable: "interview",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_vacancy_publication_due",
                schema: "recruit",
                table: "vacancy_publication",
                column: "next_attempt_at",
                filter: "status in ('queued', 'closing')");

            migrationBuilder.CreateIndex(
                name: "ux_vacancy_publication_site",
                schema: "recruit",
                table: "vacancy_publication",
                columns: new[] { "vacancy_id", "site_code" },
                unique: true,
                filter: "site_code is not null and status <> 'closed'");

            migrationBuilder.CreateIndex(
                name: "ix_interview_recording_content",
                schema: "recruit",
                table: "interview_recording",
                column: "content_since",
                filter: "content_since is not null");

            migrationBuilder.CreateIndex(
                name: "ix_interview_recording_interview_id",
                schema: "recruit",
                table: "interview_recording",
                column: "interview_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "interview_recording",
                schema: "recruit");

            migrationBuilder.DropIndex(
                name: "ix_vacancy_publication_due",
                schema: "recruit",
                table: "vacancy_publication");

            migrationBuilder.DropIndex(
                name: "ux_vacancy_publication_site",
                schema: "recruit",
                table: "vacancy_publication");

            migrationBuilder.DropColumn(
                name: "attempts",
                schema: "recruit",
                table: "vacancy_publication");

            migrationBuilder.DropColumn(
                name: "closed_at",
                schema: "recruit",
                table: "vacancy_publication");

            migrationBuilder.DropColumn(
                name: "error",
                schema: "recruit",
                table: "vacancy_publication");

            migrationBuilder.DropColumn(
                name: "external_id",
                schema: "recruit",
                table: "vacancy_publication");

            migrationBuilder.DropColumn(
                name: "next_attempt_at",
                schema: "recruit",
                table: "vacancy_publication");

            migrationBuilder.DropColumn(
                name: "site_code",
                schema: "recruit",
                table: "vacancy_publication");

            migrationBuilder.DropColumn(
                name: "status",
                schema: "recruit",
                table: "vacancy_publication");

            migrationBuilder.DropColumn(
                name: "synced_at",
                schema: "recruit",
                table: "vacancy_publication");

            migrationBuilder.DropColumn(
                name: "text",
                schema: "recruit",
                table: "vacancy_publication");

            migrationBuilder.AlterColumn<string>(
                name: "url",
                schema: "recruit",
                table: "vacancy_publication",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "character varying(1000)",
                oldMaxLength: 1000,
                oldNullable: true);
        }
    }
}
