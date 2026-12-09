using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Recruiting.Migrations
{
    /// <inheritdoc />
    public partial class AiSuggestions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ai_score",
                schema: "recruit",
                table: "application",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ai_task_id",
                schema: "recruit",
                table: "application",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "shortlist_source",
                schema: "recruit",
                table: "application",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "shortlisted_at",
                schema: "recruit",
                table: "application",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "shortlisted_by",
                schema: "recruit",
                table: "application",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ai_suggestion_decision",
                schema: "recruit",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    ai_task_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    item_key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    decision = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ai_suggestion_decision", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "candidate_profile",
                schema: "recruit",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    candidate_id = table.Column<Guid>(type: "uuid", nullable: false),
                    summary = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    total_experience_years = table.Column<decimal>(type: "numeric(4,1)", precision: 4, scale: 1, nullable: true),
                    skills = table.Column<List<string>>(type: "text[]", nullable: false),
                    languages = table.Column<string>(type: "jsonb", nullable: false),
                    experience = table.Column<string>(type: "jsonb", nullable: false),
                    education = table.Column<string>(type: "jsonb", nullable: false),
                    source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ai_task_id = table.Column<Guid>(type: "uuid", nullable: true),
                    model = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_candidate_profile", x => x.id);
                    table.ForeignKey(
                        name: "fk_candidate_profile_candidate_candidate_id",
                        column: x => x.candidate_id,
                        principalSchema: "recruit",
                        principalTable: "candidate",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "interview_question_set",
                schema: "recruit",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    vacancy_id = table.Column<Guid>(type: "uuid", nullable: false),
                    application_id = table.Column<Guid>(type: "uuid", nullable: true),
                    questions = table.Column<string>(type: "jsonb", nullable: false),
                    criteria = table.Column<string>(type: "jsonb", nullable: false),
                    source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ai_task_id = table.Column<Guid>(type: "uuid", nullable: true),
                    model = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_interview_question_set", x => x.id);
                    table.ForeignKey(
                        name: "fk_interview_question_set_application_application_id",
                        column: x => x.application_id,
                        principalSchema: "recruit",
                        principalTable: "application",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_interview_question_set_vacancy_vacancy_id",
                        column: x => x.vacancy_id,
                        principalSchema: "recruit",
                        principalTable: "vacancy",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_application_shortlist",
                schema: "recruit",
                table: "application",
                column: "vacancy_id",
                filter: "shortlisted_at is not null");

            migrationBuilder.CreateIndex(
                name: "ix_ai_suggestion_decision_ai_task_id_item_kind_item_key",
                schema: "recruit",
                table: "ai_suggestion_decision",
                columns: new[] { "ai_task_id", "item_kind", "item_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_candidate_profile_candidate_id",
                schema: "recruit",
                table: "candidate_profile",
                column: "candidate_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_interview_question_set_application_id",
                schema: "recruit",
                table: "interview_question_set",
                column: "application_id");

            migrationBuilder.CreateIndex(
                name: "ix_interview_question_set_vacancy_id_application_id",
                schema: "recruit",
                table: "interview_question_set",
                columns: new[] { "vacancy_id", "application_id" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ai_suggestion_decision",
                schema: "recruit");

            migrationBuilder.DropTable(
                name: "candidate_profile",
                schema: "recruit");

            migrationBuilder.DropTable(
                name: "interview_question_set",
                schema: "recruit");

            migrationBuilder.DropIndex(
                name: "ix_application_shortlist",
                schema: "recruit",
                table: "application");

            migrationBuilder.DropColumn(
                name: "ai_score",
                schema: "recruit",
                table: "application");

            migrationBuilder.DropColumn(
                name: "ai_task_id",
                schema: "recruit",
                table: "application");

            migrationBuilder.DropColumn(
                name: "shortlist_source",
                schema: "recruit",
                table: "application");

            migrationBuilder.DropColumn(
                name: "shortlisted_at",
                schema: "recruit",
                table: "application");

            migrationBuilder.DropColumn(
                name: "shortlisted_by",
                schema: "recruit",
                table: "application");
        }
    }
}
