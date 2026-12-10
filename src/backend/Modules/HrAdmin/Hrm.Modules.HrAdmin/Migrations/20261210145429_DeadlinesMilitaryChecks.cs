using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.HrAdmin.Migrations
{
    /// <inheritdoc />
    public partial class DeadlinesMilitaryChecks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "check_run",
                schema: "hradmin",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    job = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    found = table.Column<int>(type: "integer", nullable: false),
                    opened = table.Column<int>(type: "integer", nullable: false),
                    closed = table.Column<int>(type: "integer", nullable: false),
                    failed = table.Column<int>(type: "integer", nullable: false),
                    error_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    manual = table.Column<bool>(type: "boolean", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_check_run", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "control_task",
                schema: "hradmin",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    area = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    kind = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: false),
                    subject_key = table.Column<string>(type: "character varying(260)", maxLength: 260, nullable: false),
                    deadline_id = table.Column<Guid>(type: "uuid", nullable: true),
                    person_id = table.Column<Guid>(type: "uuid", nullable: true),
                    employment_id = table.Column<Guid>(type: "uuid", nullable: true),
                    military_record_id = table.Column<Guid>(type: "uuid", nullable: true),
                    department_id = table.Column<Guid>(type: "uuid", nullable: true),
                    permission = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    assignee_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    stage = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    due_on = table.Column<DateOnly>(type: "date", nullable: true),
                    first_seen_on = table.Column<DateOnly>(type: "date", nullable: false),
                    last_seen_on = table.Column<DateOnly>(type: "date", nullable: false),
                    resolution = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: true),
                    note = table.Column<string>(type: "text", nullable: false),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    closed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    notified_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_control_task", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "deadline",
                schema: "hradmin",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    area = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    source_ref = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    person_id = table.Column<Guid>(type: "uuid", nullable: false),
                    employment_id = table.Column<Guid>(type: "uuid", nullable: true),
                    department_id = table.Column<Guid>(type: "uuid", nullable: true),
                    due_on = table.Column<DateOnly>(type: "date", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    closed_reason = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: true),
                    manager_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_deadline", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "military_import",
                schema: "hradmin",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    adapter = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    source = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    dry_run = table.Column<bool>(type: "boolean", nullable: false),
                    created = table.Column<int>(type: "integer", nullable: false),
                    updated = table.Column<int>(type: "integer", nullable: false),
                    removed = table.Column<int>(type: "integer", nullable: false),
                    rejected = table.Column<int>(type: "integer", nullable: false),
                    errors = table.Column<string>(type: "jsonb", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_military_import", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "military_record",
                schema: "hradmin",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    source = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ext_ref = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    person_id = table.Column<Guid>(type: "uuid", nullable: false),
                    department_id = table.Column<Guid>(type: "uuid", nullable: true),
                    registration_status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    service_status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    reserved = table.Column<bool>(type: "boolean", nullable: false),
                    reserved_from = table.Column<DateOnly>(type: "date", nullable: true),
                    reserved_until = table.Column<DateOnly>(type: "date", nullable: true),
                    mobilized_on = table.Column<DateOnly>(type: "date", nullable: true),
                    demobilized_on = table.Column<DateOnly>(type: "date", nullable: true),
                    tcc = table.Column<string>(type: "text", nullable: false),
                    reservation_ref = table.Column<string>(type: "text", nullable: false),
                    import_id = table.Column<Guid>(type: "uuid", nullable: false),
                    removed_from_source_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_military_record", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "control_task_event",
                schema: "hradmin",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    task_id = table.Column<Guid>(type: "uuid", nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    kind = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_control_task_event", x => x.id);
                    table.ForeignKey(
                        name: "fk_control_task_event_control_task_task_id",
                        column: x => x.task_id,
                        principalSchema: "hradmin",
                        principalTable: "control_task",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "deadline_step",
                schema: "hradmin",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    deadline_id = table.Column<Guid>(type: "uuid", nullable: false),
                    threshold_days = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    audiences = table.Column<string[]>(type: "text[]", nullable: false),
                    recipient_user_ids = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    recipients = table.Column<string>(type: "jsonb", nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_deadline_step", x => x.id);
                    table.ForeignKey(
                        name: "fk_deadline_step_deadline_deadline_id",
                        column: x => x.deadline_id,
                        principalSchema: "hradmin",
                        principalTable: "deadline",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "military_change",
                schema: "hradmin",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    import_id = table.Column<Guid>(type: "uuid", nullable: true),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    kind = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    fields = table.Column<string[]>(type: "text[]", nullable: false),
                    values = table.Column<string>(type: "text", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_military_change", x => x.id);
                    table.ForeignKey(
                        name: "fk_military_change_military_record_record_id",
                        column: x => x.record_id,
                        principalSchema: "hradmin",
                        principalTable: "military_record",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_check_run_job_started_at",
                schema: "hradmin",
                table: "check_run",
                columns: new[] { "job", "started_at" });

            migrationBuilder.CreateIndex(
                name: "ix_control_task_area_status_department_id",
                schema: "hradmin",
                table: "control_task",
                columns: new[] { "area", "status", "department_id" });

            migrationBuilder.CreateIndex(
                name: "ix_control_task_assignee_user_id_status",
                schema: "hradmin",
                table: "control_task",
                columns: new[] { "assignee_user_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_control_task_deadline_id",
                schema: "hradmin",
                table: "control_task",
                column: "deadline_id");

            migrationBuilder.CreateIndex(
                name: "ix_control_task_kind_subject_key_closed_at",
                schema: "hradmin",
                table: "control_task",
                columns: new[] { "kind", "subject_key", "closed_at" });

            migrationBuilder.CreateIndex(
                name: "ix_control_task_military_record_id",
                schema: "hradmin",
                table: "control_task",
                column: "military_record_id");

            migrationBuilder.CreateIndex(
                name: "ux_control_task_live",
                schema: "hradmin",
                table: "control_task",
                columns: new[] { "kind", "subject_key" },
                unique: true,
                filter: "status in ('open', 'dismissed')");

            migrationBuilder.CreateIndex(
                name: "ix_control_task_event_task_id_at",
                schema: "hradmin",
                table: "control_task_event",
                columns: new[] { "task_id", "at" });

            migrationBuilder.CreateIndex(
                name: "ix_deadline_area_status_due_on",
                schema: "hradmin",
                table: "deadline",
                columns: new[] { "area", "status", "due_on" });

            migrationBuilder.CreateIndex(
                name: "ix_deadline_person_id",
                schema: "hradmin",
                table: "deadline",
                column: "person_id");

            migrationBuilder.CreateIndex(
                name: "ix_deadline_source_ref_due_on",
                schema: "hradmin",
                table: "deadline",
                columns: new[] { "source_ref", "due_on" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_deadline_step_deadline_id_threshold_days",
                schema: "hradmin",
                table: "deadline_step",
                columns: new[] { "deadline_id", "threshold_days" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_military_change_at",
                schema: "hradmin",
                table: "military_change",
                column: "at");

            migrationBuilder.CreateIndex(
                name: "ix_military_change_record_id_at",
                schema: "hradmin",
                table: "military_change",
                columns: new[] { "record_id", "at" });

            migrationBuilder.CreateIndex(
                name: "ix_military_import_started_at",
                schema: "hradmin",
                table: "military_import",
                column: "started_at");

            migrationBuilder.CreateIndex(
                name: "ix_military_record_department_id",
                schema: "hradmin",
                table: "military_record",
                column: "department_id");

            migrationBuilder.CreateIndex(
                name: "ix_military_record_person_id",
                schema: "hradmin",
                table: "military_record",
                column: "person_id");

            migrationBuilder.CreateIndex(
                name: "ix_military_record_reserved_reserved_until",
                schema: "hradmin",
                table: "military_record",
                columns: new[] { "reserved", "reserved_until" });

            migrationBuilder.CreateIndex(
                name: "ix_military_record_source_ext_ref",
                schema: "hradmin",
                table: "military_record",
                columns: new[] { "source", "ext_ref" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "check_run",
                schema: "hradmin");

            migrationBuilder.DropTable(
                name: "control_task_event",
                schema: "hradmin");

            migrationBuilder.DropTable(
                name: "deadline_step",
                schema: "hradmin");

            migrationBuilder.DropTable(
                name: "military_change",
                schema: "hradmin");

            migrationBuilder.DropTable(
                name: "military_import",
                schema: "hradmin");

            migrationBuilder.DropTable(
                name: "control_task",
                schema: "hradmin");

            migrationBuilder.DropTable(
                name: "deadline",
                schema: "hradmin");

            migrationBuilder.DropTable(
                name: "military_record",
                schema: "hradmin");
        }
    }
}
