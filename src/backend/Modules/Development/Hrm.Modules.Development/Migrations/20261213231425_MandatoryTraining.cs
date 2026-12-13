using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Development.Migrations
{
    /// <inheritdoc />
    public partial class MandatoryTraining : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string[]>(
                name: "coverage_categories",
                schema: "develop",
                table: "course",
                type: "text[]",
                nullable: false,
                defaultValueSql: "'{}'::text[]");

            migrationBuilder.AddColumn<Guid[]>(
                name: "coverage_enterprise_ids",
                schema: "develop",
                table: "course",
                type: "uuid[]",
                nullable: false,
                defaultValueSql: "'{}'::uuid[]");

            migrationBuilder.AddColumn<string[]>(
                name: "coverage_functions",
                schema: "develop",
                table: "course",
                type: "text[]",
                nullable: false,
                defaultValueSql: "'{}'::text[]");

            migrationBuilder.AddColumn<Guid[]>(
                name: "coverage_position_ids",
                schema: "develop",
                table: "course",
                type: "uuid[]",
                nullable: false,
                defaultValueSql: "'{}'::uuid[]");

            migrationBuilder.AddColumn<decimal>(
                name: "default_duration_hours",
                schema: "develop",
                table: "course",
                type: "numeric(6,2)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_mandatory",
                schema: "develop",
                table: "course",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "periodicity_months",
                schema: "develop",
                table: "course",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "briefing",
                schema: "develop",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    department_id = table.Column<Guid>(type: "uuid", nullable: false),
                    course_id = table.Column<Guid>(type: "uuid", nullable: true),
                    topic = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    held_on = table.Column<DateOnly>(type: "date", nullable: false),
                    duration_hours = table.Column<decimal>(type: "numeric(6,2)", nullable: false),
                    participants_count = table.Column<int>(type: "integer", nullable: false),
                    by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_briefing", x => x.id);
                    table.CheckConstraint("ck_briefing_participants", "participants_count >= 0");
                    table.ForeignKey(
                        name: "fk_briefing_course_course_id",
                        column: x => x.course_id,
                        principalSchema: "develop",
                        principalTable: "course",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "monthly_report",
                schema: "develop",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    month = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    generated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    by_job = table.Column<bool>(type: "boolean", nullable: false),
                    file_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    totals = table.Column<string>(type: "jsonb", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_monthly_report", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "need_calc",
                schema: "develop",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    year = table.Column<int>(type: "integer", nullable: false),
                    course_id = table.Column<Guid>(type: "uuid", nullable: true),
                    calculated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_need_calc", x => x.id);
                    table.ForeignKey(
                        name: "fk_need_calc_course_course_id",
                        column: x => x.course_id,
                        principalSchema: "develop",
                        principalTable: "course",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "training_event",
                schema: "develop",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    course_id = table.Column<Guid>(type: "uuid", nullable: false),
                    title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    starts_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    duration_hours = table.Column<decimal>(type: "numeric(6,2)", nullable: false),
                    location = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    online_link_text = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    responsible_person_id = table.Column<Guid>(type: "uuid", nullable: false),
                    responsible_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    capacity = table.Column<int>(type: "integer", nullable: false),
                    enterprise_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    reschedule_count = table.Column<int>(type: "integer", nullable: false),
                    cancel_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    actual_date = table.Column<DateOnly>(type: "date", nullable: true),
                    actual_duration_hours = table.Column<decimal>(type: "numeric(6,2)", nullable: true),
                    fact_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    fact_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_training_event", x => x.id);
                    table.CheckConstraint("ck_training_event_capacity", "capacity > 0");
                    table.CheckConstraint("ck_training_event_dates", "ends_at > starts_at");
                    table.ForeignKey(
                        name: "fk_training_event_course_course_id",
                        column: x => x.course_id,
                        principalSchema: "develop",
                        principalTable: "course",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "briefing_participant",
                schema: "develop",
                columns: table => new
                {
                    briefing_id = table.Column<Guid>(type: "uuid", nullable: false),
                    person_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_briefing_participant", x => new { x.briefing_id, x.person_id });
                    table.ForeignKey(
                        name: "fk_briefing_participant_briefing_briefing_id",
                        column: x => x.briefing_id,
                        principalSchema: "develop",
                        principalTable: "briefing",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "need_person",
                schema: "develop",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    calc_id = table.Column<Guid>(type: "uuid", nullable: false),
                    course_id = table.Column<Guid>(type: "uuid", nullable: false),
                    person_id = table.Column<Guid>(type: "uuid", nullable: false),
                    enterprise_id = table.Column<Guid>(type: "uuid", nullable: false),
                    department_id = table.Column<Guid>(type: "uuid", nullable: false),
                    valid_until = table.Column<DateOnly>(type: "date", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_need_person", x => x.id);
                    table.ForeignKey(
                        name: "fk_need_person_course_course_id",
                        column: x => x.course_id,
                        principalSchema: "develop",
                        principalTable: "course",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_need_person_need_calc_calc_id",
                        column: x => x.calc_id,
                        principalSchema: "develop",
                        principalTable: "need_calc",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "need_row",
                schema: "develop",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    calc_id = table.Column<Guid>(type: "uuid", nullable: false),
                    course_id = table.Column<Guid>(type: "uuid", nullable: false),
                    enterprise_id = table.Column<Guid>(type: "uuid", nullable: false),
                    people_count = table.Column<int>(type: "integer", nullable: false),
                    covered_count = table.Column<int>(type: "integer", nullable: false),
                    valid_count = table.Column<int>(type: "integer", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_need_row", x => x.id);
                    table.ForeignKey(
                        name: "fk_need_row_course_course_id",
                        column: x => x.course_id,
                        principalSchema: "develop",
                        principalTable: "course",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_need_row_need_calc_calc_id",
                        column: x => x.calc_id,
                        principalSchema: "develop",
                        principalTable: "need_calc",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "event_reminder",
                schema: "develop",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    person_id = table.Column<Guid>(type: "uuid", nullable: false),
                    step = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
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
                    table.PrimaryKey("pk_event_reminder", x => x.id);
                    table.ForeignKey(
                        name: "fk_event_reminder_training_event_event_id",
                        column: x => x.event_id,
                        principalSchema: "develop",
                        principalTable: "training_event",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "training_event_reschedule",
                schema: "develop",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    old_starts_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    old_ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    new_starts_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    new_ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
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
                    table.PrimaryKey("pk_training_event_reschedule", x => x.id);
                    table.ForeignKey(
                        name: "fk_training_event_reschedule_training_event_event_id",
                        column: x => x.event_id,
                        principalSchema: "develop",
                        principalTable: "training_event",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "training_participant",
                schema: "develop",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    person_id = table.Column<Guid>(type: "uuid", nullable: false),
                    department_id = table.Column<Guid>(type: "uuid", nullable: false),
                    enterprise_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    planned = table.Column<bool>(type: "boolean", nullable: false),
                    attended = table.Column<bool>(type: "boolean", nullable: true),
                    added_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    added_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_training_participant", x => x.id);
                    table.ForeignKey(
                        name: "fk_training_participant_training_event_event_id",
                        column: x => x.event_id,
                        principalSchema: "develop",
                        principalTable: "training_event",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_course_is_mandatory_status",
                schema: "develop",
                table: "course",
                columns: new[] { "is_mandatory", "status" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_course_periodicity",
                schema: "develop",
                table: "course",
                sql: "periodicity_months is null or periodicity_months between 1 and 120");

            migrationBuilder.CreateIndex(
                name: "ix_briefing_course_id",
                schema: "develop",
                table: "briefing",
                column: "course_id");

            migrationBuilder.CreateIndex(
                name: "ix_briefing_department_id_held_on",
                schema: "develop",
                table: "briefing",
                columns: new[] { "department_id", "held_on" });

            migrationBuilder.CreateIndex(
                name: "ix_briefing_held_on",
                schema: "develop",
                table: "briefing",
                column: "held_on");

            migrationBuilder.CreateIndex(
                name: "ix_briefing_participant_person_id",
                schema: "develop",
                table: "briefing_participant",
                column: "person_id");

            migrationBuilder.CreateIndex(
                name: "ix_event_reminder_at",
                schema: "develop",
                table: "event_reminder",
                column: "at");

            migrationBuilder.CreateIndex(
                name: "ix_event_reminder_event_id_person_id_step_version",
                schema: "develop",
                table: "event_reminder",
                columns: new[] { "event_id", "person_id", "step", "version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_monthly_report_month_version",
                schema: "develop",
                table: "monthly_report",
                columns: new[] { "month", "version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_need_calc_course_id",
                schema: "develop",
                table: "need_calc",
                column: "course_id");

            migrationBuilder.CreateIndex(
                name: "ix_need_calc_year_calculated_at",
                schema: "develop",
                table: "need_calc",
                columns: new[] { "year", "calculated_at" });

            migrationBuilder.CreateIndex(
                name: "ix_need_person_calc_id_course_id_enterprise_id",
                schema: "develop",
                table: "need_person",
                columns: new[] { "calc_id", "course_id", "enterprise_id" });

            migrationBuilder.CreateIndex(
                name: "ix_need_person_calc_id_person_id",
                schema: "develop",
                table: "need_person",
                columns: new[] { "calc_id", "person_id" });

            migrationBuilder.CreateIndex(
                name: "ix_need_person_course_id",
                schema: "develop",
                table: "need_person",
                column: "course_id");

            migrationBuilder.CreateIndex(
                name: "ix_need_row_calc_id_course_id_enterprise_id",
                schema: "develop",
                table: "need_row",
                columns: new[] { "calc_id", "course_id", "enterprise_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_need_row_course_id",
                schema: "develop",
                table: "need_row",
                column: "course_id");

            migrationBuilder.CreateIndex(
                name: "ix_training_event_course_id_starts_at",
                schema: "develop",
                table: "training_event",
                columns: new[] { "course_id", "starts_at" });

            migrationBuilder.CreateIndex(
                name: "ix_training_event_status_starts_at",
                schema: "develop",
                table: "training_event",
                columns: new[] { "status", "starts_at" });

            migrationBuilder.CreateIndex(
                name: "ix_training_event_reschedule_event_id",
                schema: "develop",
                table: "training_event_reschedule",
                column: "event_id");

            migrationBuilder.CreateIndex(
                name: "ix_training_participant_department_id",
                schema: "develop",
                table: "training_participant",
                column: "department_id");

            migrationBuilder.CreateIndex(
                name: "ix_training_participant_event_id_person_id",
                schema: "develop",
                table: "training_participant",
                columns: new[] { "event_id", "person_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_training_participant_person_id",
                schema: "develop",
                table: "training_participant",
                column: "person_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "briefing_participant",
                schema: "develop");

            migrationBuilder.DropTable(
                name: "event_reminder",
                schema: "develop");

            migrationBuilder.DropTable(
                name: "monthly_report",
                schema: "develop");

            migrationBuilder.DropTable(
                name: "need_person",
                schema: "develop");

            migrationBuilder.DropTable(
                name: "need_row",
                schema: "develop");

            migrationBuilder.DropTable(
                name: "training_event_reschedule",
                schema: "develop");

            migrationBuilder.DropTable(
                name: "training_participant",
                schema: "develop");

            migrationBuilder.DropTable(
                name: "briefing",
                schema: "develop");

            migrationBuilder.DropTable(
                name: "need_calc",
                schema: "develop");

            migrationBuilder.DropTable(
                name: "training_event",
                schema: "develop");

            migrationBuilder.DropIndex(
                name: "ix_course_is_mandatory_status",
                schema: "develop",
                table: "course");

            migrationBuilder.DropCheckConstraint(
                name: "ck_course_periodicity",
                schema: "develop",
                table: "course");

            migrationBuilder.DropColumn(
                name: "coverage_categories",
                schema: "develop",
                table: "course");

            migrationBuilder.DropColumn(
                name: "coverage_enterprise_ids",
                schema: "develop",
                table: "course");

            migrationBuilder.DropColumn(
                name: "coverage_functions",
                schema: "develop",
                table: "course");

            migrationBuilder.DropColumn(
                name: "coverage_position_ids",
                schema: "develop",
                table: "course");

            migrationBuilder.DropColumn(
                name: "default_duration_hours",
                schema: "develop",
                table: "course");

            migrationBuilder.DropColumn(
                name: "is_mandatory",
                schema: "develop",
                table: "course");

            migrationBuilder.DropColumn(
                name: "periodicity_months",
                schema: "develop",
                table: "course");
        }
    }
}
