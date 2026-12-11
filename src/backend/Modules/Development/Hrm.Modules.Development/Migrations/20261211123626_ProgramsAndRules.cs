using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Development.Migrations
{
    /// <inheritdoc />
    public partial class ProgramsAndRules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "program_enrolment_id",
                schema: "develop",
                table: "assignment",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "placement_seen",
                schema: "develop",
                columns: table => new
                {
                    person_id = table.Column<Guid>(type: "uuid", nullable: false),
                    employment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    department_id = table.Column<Guid>(type: "uuid", nullable: false),
                    position_id = table.Column<Guid>(type: "uuid", nullable: false),
                    is_manager = table.Column<bool>(type: "boolean", nullable: false),
                    seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_placement_seen", x => x.person_id);
                });

            migrationBuilder.CreateTable(
                name: "program",
                schema: "develop",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_program", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "trigger_run",
                schema: "develop",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    reason = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    hires = table.Column<int>(type: "integer", nullable: false),
                    transfers = table.Column<int>(type: "integer", nullable: false),
                    managers = table.Column<int>(type: "integer", nullable: false),
                    decided_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_trigger_run", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "assignment_rule",
                schema: "develop",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    trigger = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    target = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    course_id = table.Column<Guid>(type: "uuid", nullable: true),
                    program_id = table.Column<Guid>(type: "uuid", nullable: true),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    due_days = table.Column<int>(type: "integer", nullable: true),
                    department_ids = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    position_ids = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    skip_if_completed = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    first_activated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    activated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_assignment_rule", x => x.id);
                    table.CheckConstraint("ck_assignment_rule_target", "(course_id is null) <> (program_id is null)");
                    table.ForeignKey(
                        name: "fk_assignment_rule_course_course_id",
                        column: x => x.course_id,
                        principalSchema: "develop",
                        principalTable: "course",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_assignment_rule_program_program_id",
                        column: x => x.program_id,
                        principalSchema: "develop",
                        principalTable: "program",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "program_course",
                schema: "develop",
                columns: table => new
                {
                    program_id = table.Column<Guid>(type: "uuid", nullable: false),
                    course_id = table.Column<Guid>(type: "uuid", nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    due_days = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_program_course", x => new { x.program_id, x.course_id });
                    table.CheckConstraint("ck_program_course_due_days", "due_days is null or due_days between 1 and 730");
                    table.ForeignKey(
                        name: "fk_program_course_course_course_id",
                        column: x => x.course_id,
                        principalSchema: "develop",
                        principalTable: "course",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_program_course_program_program_id",
                        column: x => x.program_id,
                        principalSchema: "develop",
                        principalTable: "program",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "program_enrolment",
                schema: "develop",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    program_id = table.Column<Guid>(type: "uuid", nullable: false),
                    person_id = table.Column<Guid>(type: "uuid", nullable: false),
                    department_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    source_ref = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    started_on = table.Column<DateOnly>(type: "date", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    completed_on = table.Column<DateOnly>(type: "date", nullable: true),
                    cancelled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cancel_reason = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    course_ids = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    mandatory_course_ids = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_program_enrolment", x => x.id);
                    table.ForeignKey(
                        name: "fk_program_enrolment_program_program_id",
                        column: x => x.program_id,
                        principalSchema: "develop",
                        principalTable: "program",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "trigger_event",
                schema: "develop",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    trigger = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    source_ref = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    person_id = table.Column<Guid>(type: "uuid", nullable: false),
                    employment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    department_id = table.Column<Guid>(type: "uuid", nullable: false),
                    position_id = table.Column<Guid>(type: "uuid", nullable: false),
                    prev_position_id = table.Column<Guid>(type: "uuid", nullable: true),
                    occurred_on = table.Column<DateOnly>(type: "date", nullable: false),
                    detected_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    processed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_trigger_event", x => x.id);
                    table.ForeignKey(
                        name: "fk_trigger_event_trigger_run_run_id",
                        column: x => x.run_id,
                        principalSchema: "develop",
                        principalTable: "trigger_run",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "rule_application",
                schema: "develop",
                columns: table => new
                {
                    rule_id = table.Column<Guid>(type: "uuid", nullable: false),
                    trigger_event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    outcome = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    assignment_id = table.Column<Guid>(type: "uuid", nullable: true),
                    program_enrolment_id = table.Column<Guid>(type: "uuid", nullable: true),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_rule_application", x => new { x.rule_id, x.trigger_event_id });
                    table.ForeignKey(
                        name: "fk_rule_application_assignment_rule_rule_id",
                        column: x => x.rule_id,
                        principalSchema: "develop",
                        principalTable: "assignment_rule",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_rule_application_trigger_event_trigger_event_id",
                        column: x => x.trigger_event_id,
                        principalSchema: "develop",
                        principalTable: "trigger_event",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_assignment_program_enrolment_id",
                schema: "develop",
                table: "assignment",
                column: "program_enrolment_id");

            migrationBuilder.CreateIndex(
                name: "ix_assignment_rule_course_id",
                schema: "develop",
                table: "assignment_rule",
                column: "course_id");

            migrationBuilder.CreateIndex(
                name: "ix_assignment_rule_program_id",
                schema: "develop",
                table: "assignment_rule",
                column: "program_id");

            migrationBuilder.CreateIndex(
                name: "ix_assignment_rule_trigger_status",
                schema: "develop",
                table: "assignment_rule",
                columns: new[] { "trigger", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_placement_seen_position_id_department_id",
                schema: "develop",
                table: "placement_seen",
                columns: new[] { "position_id", "department_id" });

            migrationBuilder.CreateIndex(
                name: "ix_program_status_title",
                schema: "develop",
                table: "program",
                columns: new[] { "status", "title" });

            migrationBuilder.CreateIndex(
                name: "ix_program_course_course_id",
                schema: "develop",
                table: "program_course",
                column: "course_id");

            migrationBuilder.CreateIndex(
                name: "ix_program_enrolment_department_id_status",
                schema: "develop",
                table: "program_enrolment",
                columns: new[] { "department_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_program_enrolment_person_id_status",
                schema: "develop",
                table: "program_enrolment",
                columns: new[] { "person_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_program_enrolment_program_id_person_id",
                schema: "develop",
                table: "program_enrolment",
                columns: new[] { "program_id", "person_id" },
                unique: true,
                filter: "status = 'active'");

            migrationBuilder.CreateIndex(
                name: "ix_rule_application_rule_id_at",
                schema: "develop",
                table: "rule_application",
                columns: new[] { "rule_id", "at" });

            migrationBuilder.CreateIndex(
                name: "ix_rule_application_trigger_event_id",
                schema: "develop",
                table: "rule_application",
                column: "trigger_event_id");

            migrationBuilder.CreateIndex(
                name: "ix_trigger_event_person_id",
                schema: "develop",
                table: "trigger_event",
                column: "person_id");

            migrationBuilder.CreateIndex(
                name: "ix_trigger_event_run_id_processed_at",
                schema: "develop",
                table: "trigger_event",
                columns: new[] { "run_id", "processed_at" });

            migrationBuilder.CreateIndex(
                name: "ix_trigger_event_source_ref",
                schema: "develop",
                table: "trigger_event",
                column: "source_ref",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_trigger_run_status",
                schema: "develop",
                table: "trigger_run",
                column: "status");

            migrationBuilder.AddForeignKey(
                name: "fk_assignment_enrolments_program_enrolment_id",
                schema: "develop",
                table: "assignment",
                column: "program_enrolment_id",
                principalSchema: "develop",
                principalTable: "program_enrolment",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_assignment_enrolments_program_enrolment_id",
                schema: "develop",
                table: "assignment");

            migrationBuilder.DropTable(
                name: "placement_seen",
                schema: "develop");

            migrationBuilder.DropTable(
                name: "program_course",
                schema: "develop");

            migrationBuilder.DropTable(
                name: "program_enrolment",
                schema: "develop");

            migrationBuilder.DropTable(
                name: "rule_application",
                schema: "develop");

            migrationBuilder.DropTable(
                name: "assignment_rule",
                schema: "develop");

            migrationBuilder.DropTable(
                name: "trigger_event",
                schema: "develop");

            migrationBuilder.DropTable(
                name: "program",
                schema: "develop");

            migrationBuilder.DropTable(
                name: "trigger_run",
                schema: "develop");

            migrationBuilder.DropIndex(
                name: "ix_assignment_program_enrolment_id",
                schema: "develop",
                table: "assignment");

            migrationBuilder.DropColumn(
                name: "program_enrolment_id",
                schema: "develop",
                table: "assignment");
        }
    }
}
