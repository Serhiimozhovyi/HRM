using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.HrAdmin.Migrations
{
    /// <inheritdoc />
    public partial class HrEvents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateSequence(
                name: "hr_event_number_seq",
                schema: "hradmin");

            migrationBuilder.CreateTable(
                name: "hr_event",
                schema: "hradmin",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<long>(type: "bigint", nullable: false, defaultValueSql: "nextval('hradmin.hr_event_number_seq')"),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    origin = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    source_ref = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    request_id = table.Column<Guid>(type: "uuid", nullable: true),
                    person_id = table.Column<Guid>(type: "uuid", nullable: true),
                    employment_id = table.Column<Guid>(type: "uuid", nullable: true),
                    department_id = table.Column<Guid>(type: "uuid", nullable: false),
                    target_department_id = table.Column<Guid>(type: "uuid", nullable: true),
                    target_position_id = table.Column<Guid>(type: "uuid", nullable: true),
                    staffing_unit_id = table.Column<Guid>(type: "uuid", nullable: true),
                    effective_date = table.Column<DateOnly>(type: "date", nullable: false),
                    temporary_until = table.Column<DateOnly>(type: "date", nullable: true),
                    status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    current_step = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    handler_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    checks = table.Column<string[]>(type: "text[]", nullable: false),
                    mismatch_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    backfilled = table.Column<bool>(type: "boolean", nullable: false),
                    done_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cancelled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    purged_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    note = table.Column<string>(type: "text", nullable: false),
                    cancel_reason = table.Column<string>(type: "text", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_hr_event", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "hr_event_log",
                schema: "hradmin",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    kind = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    step = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    data = table.Column<string>(type: "jsonb", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_hr_event_log", x => x.id);
                    table.ForeignKey(
                        name: "fk_hr_event_log_hr_event_event_id",
                        column: x => x.event_id,
                        principalSchema: "hradmin",
                        principalTable: "hr_event",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "hr_event_step",
                schema: "hradmin",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    seq = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    activated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    due_on = table.Column<DateOnly>(type: "date", nullable: true),
                    done_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    done_by = table.Column<Guid>(type: "uuid", nullable: true),
                    done_origin = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    reference = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    reference_date = table.Column<DateOnly>(type: "date", nullable: true),
                    external_ref = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    note = table.Column<string>(type: "text", nullable: false),
                    skip_reason = table.Column<string>(type: "text", nullable: false),
                    overdue_notified_on = table.Column<DateOnly>(type: "date", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_hr_event_step", x => x.id);
                    table.CheckConstraint("ck_hr_event_step_done_origin", "status <> 'done' or (done_origin is not null and done_at is not null)");
                    table.CheckConstraint("ck_hr_event_step_onec_reference", "not (code = 'onec' and status = 'done') or (reference_date is not null and (reference is not null or done_origin = 'source'))");
                    table.CheckConstraint("ck_hr_event_step_source", "done_origin is distinct from 'source' or (code = 'prepare' and status = 'skipped') or (code = 'onec' and status = 'done')");
                    table.ForeignKey(
                        name: "fk_hr_event_step_hr_event_event_id",
                        column: x => x.event_id,
                        principalSchema: "hradmin",
                        principalTable: "hr_event",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_hr_event_handler_user_id_status",
                schema: "hradmin",
                table: "hr_event",
                columns: new[] { "handler_user_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_hr_event_kind_effective_date",
                schema: "hradmin",
                table: "hr_event",
                columns: new[] { "kind", "effective_date" });

            migrationBuilder.CreateIndex(
                name: "ix_hr_event_number",
                schema: "hradmin",
                table: "hr_event",
                column: "number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_hr_event_person_id_kind",
                schema: "hradmin",
                table: "hr_event",
                columns: new[] { "person_id", "kind" },
                filter: "status in ('open', 'in_progress', 'awaiting_confirmation')");

            migrationBuilder.CreateIndex(
                name: "ix_hr_event_source_ref",
                schema: "hradmin",
                table: "hr_event",
                column: "source_ref",
                unique: true,
                filter: "source_ref is not null");

            migrationBuilder.CreateIndex(
                name: "ix_hr_event_status_department_id",
                schema: "hradmin",
                table: "hr_event",
                columns: new[] { "status", "department_id" });

            migrationBuilder.CreateIndex(
                name: "ix_hr_event_target_department_id",
                schema: "hradmin",
                table: "hr_event",
                column: "target_department_id");

            migrationBuilder.CreateIndex(
                name: "ix_hr_event_log_event_id_at",
                schema: "hradmin",
                table: "hr_event_log",
                columns: new[] { "event_id", "at" });

            migrationBuilder.CreateIndex(
                name: "ix_hr_event_step_event_id_code",
                schema: "hradmin",
                table: "hr_event_step",
                columns: new[] { "event_id", "code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_hr_event_step_status_due_on",
                schema: "hradmin",
                table: "hr_event_step",
                columns: new[] { "status", "due_on" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "hr_event_log",
                schema: "hradmin");

            migrationBuilder.DropTable(
                name: "hr_event_step",
                schema: "hradmin");

            migrationBuilder.DropTable(
                name: "hr_event",
                schema: "hradmin");

            migrationBuilder.DropSequence(
                name: "hr_event_number_seq",
                schema: "hradmin");
        }
    }
}
