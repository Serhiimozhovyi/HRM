using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Psychology.Migrations
{
    /// <inheritdoc />
    public partial class CandidateAssessments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateSequence(
                name: "assessment_code",
                schema: "psych");

            // Зріз 2: дія accept_responsibility має 21 символ, тож action розширюється до varchar(32). Check-обмежень у psych немає:
            // значення перевіряє домен (Vocabulary.AccessActions).
            migrationBuilder.AlterColumn<string>(
                name: "action",
                schema: "psych",
                table: "access_log",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(16)",
                oldMaxLength: 16);

            // Картки психодіагностики й співбесід кандидатів (TDD candidate-assessments): відкриті лише дати, коди, enterprise_id і автор;
            // зв'язок із заявкою й кандидатом — HMAC (application_hash, candidate_hash). Права — за PsychRoleGrants (усе в psych — hrm_psych).
            migrationBuilder.CreateTable(
                name: "assessment",
                schema: "psych",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<long>(type: "bigint", nullable: false, defaultValueSql: "nextval('psych.assessment_code')"),
                    application_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    candidate_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    identity_protected = table.Column<string>(type: "text", nullable: false),
                    candidate_name_protected = table.Column<string>(type: "text", nullable: false),
                    snapshot_protected = table.Column<string>(type: "text", nullable: false),
                    comment_protected = table.Column<string>(type: "text", nullable: true),
                    adaptation_notes_protected = table.Column<string>(type: "text", nullable: true),
                    enterprise_id = table.Column<Guid>(type: "uuid", nullable: true),
                    activity_type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    staff_id = table.Column<Guid>(type: "uuid", nullable: false),
                    held_on = table.Column<DateOnly>(type: "date", nullable: false),
                    consent_version = table.Column<int>(type: "integer", nullable: false),
                    consent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    consent_source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    conclusion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    finalized_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    amended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    responsibility_by = table.Column<Guid>(type: "uuid", nullable: true),
                    responsibility_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    responsibility_revision = table.Column<int>(type: "integer", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_assessment", x => x.id);
                    table.ForeignKey(
                        name: "fk_assessment_staff_staff_id",
                        column: x => x.staff_id,
                        principalSchema: "psych",
                        principalTable: "staff",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_assessment_candidate_hash",
                schema: "psych",
                table: "assessment",
                column: "candidate_hash");

            migrationBuilder.CreateIndex(
                name: "ix_assessment_enterprise_id_held_on",
                schema: "psych",
                table: "assessment",
                columns: new[] { "enterprise_id", "held_on" });

            migrationBuilder.CreateIndex(
                name: "ix_assessment_held_on",
                schema: "psych",
                table: "assessment",
                column: "held_on");

            migrationBuilder.CreateIndex(
                name: "ix_assessment_staff_id_status",
                schema: "psych",
                table: "assessment",
                columns: new[] { "staff_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ux_assessment_application_activity",
                schema: "psych",
                table: "assessment",
                columns: new[] { "application_hash", "activity_type" },
                unique: true,
                filter: "application_hash is not null");

            migrationBuilder.CreateIndex(
                name: "ux_assessment_code",
                schema: "psych",
                table: "assessment",
                column: "code",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "assessment",
                schema: "psych");

            migrationBuilder.DropSequence(
                name: "assessment_code",
                schema: "psych");

            migrationBuilder.AlterColumn<string>(
                name: "action",
                schema: "psych",
                table: "access_log",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(32)",
                oldMaxLength: 32);
        }
    }
}
