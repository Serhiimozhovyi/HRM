using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Development.Migrations
{
    /// <inheritdoc />
    public partial class Assessments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "competency_model",
                schema: "develop",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    scale = table.Column<string[]>(type: "text[]", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    is_sample = table.Column<bool>(type: "boolean", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_competency_model", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "assessment_session",
                schema: "develop",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    model_id = table.Column<Guid>(type: "uuid", nullable: false),
                    roles = table.Column<string[]>(type: "text[]", nullable: false),
                    ends_on = table.Column<DateOnly>(type: "date", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    owner_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    min_group = table.Column<int>(type: "integer", nullable: false),
                    activated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    reminded_for = table.Column<DateOnly>(type: "date", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_assessment_session", x => x.id);
                    table.ForeignKey(
                        name: "fk_assessment_session_competency_model_model_id",
                        column: x => x.model_id,
                        principalSchema: "develop",
                        principalTable: "competency_model",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "competency",
                schema: "develop",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    model_id = table.Column<Guid>(type: "uuid", nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false),
                    category = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    indicators = table.Column<string[]>(type: "text[]", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_competency", x => x.id);
                    table.ForeignKey(
                        name: "fk_competency_competency_model_model_id",
                        column: x => x.model_id,
                        principalSchema: "develop",
                        principalTable: "competency_model",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "assessment_subject",
                schema: "develop",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    session_id = table.Column<Guid>(type: "uuid", nullable: false),
                    person_id = table.Column<Guid>(type: "uuid", nullable: false),
                    department_id = table.Column<Guid>(type: "uuid", nullable: false),
                    overall = table.Column<decimal>(type: "numeric(4,2)", nullable: true),
                    conclusion = table.Column<string>(type: "text", nullable: false),
                    conclusion_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    released_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    released_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_assessment_subject", x => x.id);
                    table.ForeignKey(
                        name: "fk_assessment_subject_assessment_session_session_id",
                        column: x => x.session_id,
                        principalSchema: "develop",
                        principalTable: "assessment_session",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "assessment_answer",
                schema: "develop",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    subject_id = table.Column<Guid>(type: "uuid", nullable: false),
                    role = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    payload = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_assessment_answer", x => x.id);
                    table.ForeignKey(
                        name: "fk_assessment_answer_assessment_subject_subject_id",
                        column: x => x.subject_id,
                        principalSchema: "develop",
                        principalTable: "assessment_subject",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "assessment_answer_queue",
                schema: "develop",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    subject_id = table.Column<Guid>(type: "uuid", nullable: false),
                    role = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    payload = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_assessment_answer_queue", x => x.id);
                    table.ForeignKey(
                        name: "fk_assessment_answer_queue_assessment_subject_subject_id",
                        column: x => x.subject_id,
                        principalSchema: "develop",
                        principalTable: "assessment_subject",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "assessment_rater",
                schema: "develop",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    subject_id = table.Column<Guid>(type: "uuid", nullable: false),
                    person_id = table.Column<Guid>(type: "uuid", nullable: false),
                    role = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_assessment_rater", x => x.id);
                    table.ForeignKey(
                        name: "fk_assessment_rater_assessment_subject_subject_id",
                        column: x => x.subject_id,
                        principalSchema: "develop",
                        principalTable: "assessment_subject",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_assessment_answer_subject_id",
                schema: "develop",
                table: "assessment_answer",
                column: "subject_id");

            migrationBuilder.CreateIndex(
                name: "ix_assessment_answer_queue_subject_id",
                schema: "develop",
                table: "assessment_answer_queue",
                column: "subject_id");

            migrationBuilder.CreateIndex(
                name: "ix_assessment_rater_person_id_status",
                schema: "develop",
                table: "assessment_rater",
                columns: new[] { "person_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_assessment_rater_subject_id_person_id",
                schema: "develop",
                table: "assessment_rater",
                columns: new[] { "subject_id", "person_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_assessment_session_model_id",
                schema: "develop",
                table: "assessment_session",
                column: "model_id");

            migrationBuilder.CreateIndex(
                name: "ix_assessment_session_status_ends_on",
                schema: "develop",
                table: "assessment_session",
                columns: new[] { "status", "ends_on" });

            migrationBuilder.CreateIndex(
                name: "ix_assessment_subject_department_id",
                schema: "develop",
                table: "assessment_subject",
                column: "department_id");

            migrationBuilder.CreateIndex(
                name: "ix_assessment_subject_person_id",
                schema: "develop",
                table: "assessment_subject",
                column: "person_id");

            migrationBuilder.CreateIndex(
                name: "ix_assessment_subject_session_id_person_id",
                schema: "develop",
                table: "assessment_subject",
                columns: new[] { "session_id", "person_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_competency_model_id_position",
                schema: "develop",
                table: "competency",
                columns: new[] { "model_id", "position" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "assessment_answer",
                schema: "develop");

            migrationBuilder.DropTable(
                name: "assessment_answer_queue",
                schema: "develop");

            migrationBuilder.DropTable(
                name: "assessment_rater",
                schema: "develop");

            migrationBuilder.DropTable(
                name: "competency",
                schema: "develop");

            migrationBuilder.DropTable(
                name: "assessment_subject",
                schema: "develop");

            migrationBuilder.DropTable(
                name: "assessment_session",
                schema: "develop");

            migrationBuilder.DropTable(
                name: "competency_model",
                schema: "develop");
        }
    }
}
