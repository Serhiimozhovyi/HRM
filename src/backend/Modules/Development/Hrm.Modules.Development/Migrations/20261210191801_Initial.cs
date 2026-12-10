using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Development.Migrations
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "develop");

            migrationBuilder.CreateTable(
                name: "course",
                schema: "develop",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    source = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ext_ref = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    provider = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    direction = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    format = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    hours = table.Column<decimal>(type: "numeric(6,2)", nullable: true),
                    url = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    default_due_days = table.Column<int>(type: "integer", nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    archived_from_source_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_from_request_id = table.Column<Guid>(type: "uuid", nullable: true),
                    synced_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_course", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "learner_link",
                schema: "develop",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    person_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    learner_key = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    matched_by = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    matched_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_learner_link", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "learning_request",
                schema: "develop",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    hr_request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    hr_request_number = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    person_id = table.Column<Guid>(type: "uuid", nullable: true),
                    employment_id = table.Column<Guid>(type: "uuid", nullable: true),
                    department_id = table.Column<Guid>(type: "uuid", nullable: false),
                    initiator_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    program_title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    provider = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    format = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    date_from = table.Column<DateOnly>(type: "date", nullable: true),
                    date_to = table.Column<DateOnly>(type: "date", nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    assignment_id = table.Column<Guid>(type: "uuid", nullable: true),
                    handled_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    handled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    hr_done_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    hr_attempts = table.Column<int>(type: "integer", nullable: false),
                    hr_next_attempt_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_learning_request", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "lms_exchange",
                schema: "develop",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    adapter = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    source = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    kind = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    dry_run = table.Column<bool>(type: "boolean", nullable: false),
                    created = table.Column<int>(type: "integer", nullable: false),
                    updated = table.Column<int>(type: "integer", nullable: false),
                    archived = table.Column<int>(type: "integer", nullable: false),
                    restored = table.Column<int>(type: "integer", nullable: false),
                    rejected = table.Column<int>(type: "integer", nullable: false),
                    errors = table.Column<string>(type: "jsonb", nullable: false),
                    watermark = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_lms_exchange", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "assignment",
                schema: "develop",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    course_id = table.Column<Guid>(type: "uuid", nullable: false),
                    person_id = table.Column<Guid>(type: "uuid", nullable: false),
                    employment_id = table.Column<Guid>(type: "uuid", nullable: true),
                    department_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    source_ref = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    assigned_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    assigned_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    due_on = table.Column<DateOnly>(type: "date", nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    completed_on = table.Column<DateOnly>(type: "date", nullable: true),
                    completion_source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    completion_id = table.Column<Guid>(type: "uuid", nullable: true),
                    cancelled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cancel_reason = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    note = table.Column<string>(type: "text", nullable: false),
                    lms_enrol_status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    lms_attempts = table.Column<int>(type: "integer", nullable: false),
                    lms_next_attempt_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    lms_last_error = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_assignment", x => x.id);
                    table.ForeignKey(
                        name: "fk_assignment_course_course_id",
                        column: x => x.course_id,
                        principalSchema: "develop",
                        principalTable: "course",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "assignment_batch",
                schema: "develop",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    course_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    due_on = table.Column<DateOnly>(type: "date", nullable: true),
                    due_days = table.Column<int>(type: "integer", nullable: true),
                    filter = table.Column<string>(type: "jsonb", nullable: false),
                    created = table.Column<int>(type: "integer", nullable: false),
                    skipped_existing = table.Column<int>(type: "integer", nullable: false),
                    skipped_inactive = table.Column<int>(type: "integer", nullable: false),
                    by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_assignment_batch", x => x.id);
                    table.ForeignKey(
                        name: "fk_assignment_batch_course_course_id",
                        column: x => x.course_id,
                        principalSchema: "develop",
                        principalTable: "course",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "completion",
                schema: "develop",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    course_id = table.Column<Guid>(type: "uuid", nullable: false),
                    person_id = table.Column<Guid>(type: "uuid", nullable: false),
                    completed_on = table.Column<DateOnly>(type: "date", nullable: false),
                    score = table.Column<decimal>(type: "numeric(5,2)", nullable: true),
                    hours = table.Column<decimal>(type: "numeric(6,2)", nullable: true),
                    source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ext_ref = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    exchange_id = table.Column<Guid>(type: "uuid", nullable: true),
                    recorded_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    note = table.Column<string>(type: "text", nullable: false),
                    lms_confirmed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_completion", x => x.id);
                    table.ForeignKey(
                        name: "fk_completion_course_course_id",
                        column: x => x.course_id,
                        principalSchema: "develop",
                        principalTable: "course",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "reminder_step",
                schema: "develop",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    assignment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    step = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_reminder_step", x => x.id);
                    table.ForeignKey(
                        name: "fk_reminder_step_assignment_assignment_id",
                        column: x => x.assignment_id,
                        principalSchema: "develop",
                        principalTable: "assignment",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_assignment_course_id_person_id",
                schema: "develop",
                table: "assignment",
                columns: new[] { "course_id", "person_id" },
                unique: true,
                filter: "status in ('assigned','in_progress')");

            migrationBuilder.CreateIndex(
                name: "ix_assignment_department_id_status",
                schema: "develop",
                table: "assignment",
                columns: new[] { "department_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_assignment_lms_enrol_status_lms_next_attempt_at",
                schema: "develop",
                table: "assignment",
                columns: new[] { "lms_enrol_status", "lms_next_attempt_at" });

            migrationBuilder.CreateIndex(
                name: "ix_assignment_person_id_status",
                schema: "develop",
                table: "assignment",
                columns: new[] { "person_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_assignment_status_due_on",
                schema: "develop",
                table: "assignment",
                columns: new[] { "status", "due_on" });

            migrationBuilder.CreateIndex(
                name: "ix_assignment_batch_course_id",
                schema: "develop",
                table: "assignment_batch",
                column: "course_id");

            migrationBuilder.CreateIndex(
                name: "ix_completion_course_id_person_id_completed_on",
                schema: "develop",
                table: "completion",
                columns: new[] { "course_id", "person_id", "completed_on" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_completion_person_id_completed_on",
                schema: "develop",
                table: "completion",
                columns: new[] { "person_id", "completed_on" });

            migrationBuilder.CreateIndex(
                name: "ix_course_source_ext_ref",
                schema: "develop",
                table: "course",
                columns: new[] { "source", "ext_ref" },
                unique: true,
                filter: "ext_ref is not null");

            migrationBuilder.CreateIndex(
                name: "ix_course_status_title",
                schema: "develop",
                table: "course",
                columns: new[] { "status", "title" });

            migrationBuilder.CreateIndex(
                name: "ix_learner_link_source_person_id",
                schema: "develop",
                table: "learner_link",
                columns: new[] { "source", "person_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_learning_request_hr_request_id",
                schema: "develop",
                table: "learning_request",
                column: "hr_request_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_learning_request_status_department_id",
                schema: "develop",
                table: "learning_request",
                columns: new[] { "status", "department_id" });

            migrationBuilder.CreateIndex(
                name: "ix_lms_exchange_started_at",
                schema: "develop",
                table: "lms_exchange",
                column: "started_at");

            migrationBuilder.CreateIndex(
                name: "ix_reminder_step_assignment_id_step",
                schema: "develop",
                table: "reminder_step",
                columns: new[] { "assignment_id", "step" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "assignment_batch",
                schema: "develop");

            migrationBuilder.DropTable(
                name: "completion",
                schema: "develop");

            migrationBuilder.DropTable(
                name: "learner_link",
                schema: "develop");

            migrationBuilder.DropTable(
                name: "learning_request",
                schema: "develop");

            migrationBuilder.DropTable(
                name: "lms_exchange",
                schema: "develop");

            migrationBuilder.DropTable(
                name: "reminder_step",
                schema: "develop");

            migrationBuilder.DropTable(
                name: "assignment",
                schema: "develop");

            migrationBuilder.DropTable(
                name: "course",
                schema: "develop");
        }
    }
}
