using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Reports.Migrations
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "reports");

            migrationBuilder.CreateTable(
                name: "department_month",
                schema: "reports",
                columns: table => new
                {
                    month = table.Column<DateOnly>(type: "date", nullable: false),
                    department_id = table.Column<Guid>(type: "uuid", nullable: false),
                    parent_id = table.Column<Guid>(type: "uuid", nullable: true),
                    path = table.Column<string>(type: "text", nullable: false),
                    depth = table.Column<int>(type: "integer", nullable: false),
                    name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    enterprise_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_department_month", x => new { x.month, x.department_id });
                });

            migrationBuilder.CreateTable(
                name: "employment_month",
                schema: "reports",
                columns: table => new
                {
                    month = table.Column<DateOnly>(type: "date", nullable: false),
                    employment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    staffing_unit_id = table.Column<Guid>(type: "uuid", nullable: false),
                    fte = table.Column<decimal>(type: "numeric(4,2)", precision: 4, scale: 2, nullable: false),
                    employment_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    department_id = table.Column<Guid>(type: "uuid", nullable: false),
                    enterprise_id = table.Column<Guid>(type: "uuid", nullable: false),
                    position_id = table.Column<Guid>(type: "uuid", nullable: false),
                    segment = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    function = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    category = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    person_id = table.Column<Guid>(type: "uuid", nullable: false),
                    active_from = table.Column<DateOnly>(type: "date", nullable: false),
                    active_to = table.Column<DateOnly>(type: "date", nullable: false),
                    active_end = table.Column<bool>(type: "boolean", nullable: false),
                    hired_on = table.Column<DateOnly>(type: "date", nullable: true),
                    tenure_start = table.Column<DateOnly>(type: "date", nullable: false),
                    left_on = table.Column<DateOnly>(type: "date", nullable: true),
                    exit_kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    exit_reason = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    absent_days = table.Column<int>(type: "integer", nullable: false),
                    long_absence_end = table.Column<bool>(type: "boolean", nullable: false),
                    late_mapped = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_employment_month", x => new { x.month, x.employment_id });
                });

            migrationBuilder.CreateTable(
                name: "enterprise_month",
                schema: "reports",
                columns: table => new
                {
                    month = table.Column<DateOnly>(type: "date", nullable: false),
                    enterprise_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    segment = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_enterprise_month", x => new { x.month, x.enterprise_id });
                });

            migrationBuilder.CreateTable(
                name: "military_month",
                schema: "reports",
                columns: table => new
                {
                    month = table.Column<DateOnly>(type: "date", nullable: false),
                    enterprise_id = table.Column<Guid>(type: "uuid", nullable: false),
                    liable = table.Column<int>(type: "integer", nullable: false),
                    reserved = table.Column<int>(type: "integer", nullable: false),
                    reserved_ending60 = table.Column<int>(type: "integer", nullable: false),
                    mobilized = table.Column<int>(type: "integer", nullable: false),
                    demobilized_active = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_military_month", x => new { x.month, x.enterprise_id });
                });

            migrationBuilder.CreateTable(
                name: "position_month",
                schema: "reports",
                columns: table => new
                {
                    month = table.Column<DateOnly>(type: "date", nullable: false),
                    position_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    category = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    function = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_position_month", x => new { x.month, x.position_id });
                });

            migrationBuilder.CreateTable(
                name: "snapshot_run",
                schema: "reports",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    month = table.Column<DateOnly>(type: "date", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    approximate = table.Column<string[]>(type: "text[]", nullable: false),
                    facts_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    late_mapped = table.Column<int>(type: "integer", nullable: false),
                    military_counted = table.Column<bool>(type: "boolean", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    rows = table.Column<string>(type: "jsonb", nullable: false),
                    sources = table.Column<string>(type: "jsonb", nullable: false),
                    trigger = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    error_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_snapshot_run", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "staffing_month",
                schema: "reports",
                columns: table => new
                {
                    month = table.Column<DateOnly>(type: "date", nullable: false),
                    staffing_unit_id = table.Column<Guid>(type: "uuid", nullable: false),
                    department_id = table.Column<Guid>(type: "uuid", nullable: false),
                    position_id = table.Column<Guid>(type: "uuid", nullable: false),
                    rate = table.Column<decimal>(type: "numeric(6,2)", precision: 6, scale: 2, nullable: false),
                    filled_fte = table.Column<decimal>(type: "numeric(8,2)", precision: 8, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_staffing_month", x => new { x.month, x.staffing_unit_id });
                });

            migrationBuilder.CreateTable(
                name: "vacancy_month",
                schema: "reports",
                columns: table => new
                {
                    month = table.Column<DateOnly>(type: "date", nullable: false),
                    vacancy_id = table.Column<Guid>(type: "uuid", nullable: false),
                    department_id = table.Column<Guid>(type: "uuid", nullable: false),
                    enterprise_id = table.Column<Guid>(type: "uuid", nullable: false),
                    openings = table.Column<int>(type: "integer", nullable: false),
                    hired = table.Column<int>(type: "integer", nullable: false),
                    opened_on = table.Column<DateOnly>(type: "date", nullable: false),
                    closed_on = table.Column<DateOnly>(type: "date", nullable: true),
                    open_end = table.Column<bool>(type: "boolean", nullable: false),
                    age_days_end = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_vacancy_month", x => new { x.month, x.vacancy_id });
                });

            migrationBuilder.CreateIndex(
                name: "ix_employment_month_month_department_id",
                schema: "reports",
                table: "employment_month",
                columns: new[] { "month", "department_id" });

            migrationBuilder.CreateIndex(
                name: "ix_employment_month_person_id_month",
                schema: "reports",
                table: "employment_month",
                columns: new[] { "person_id", "month" });

            migrationBuilder.CreateIndex(
                name: "ix_snapshot_run_month_finished_at",
                schema: "reports",
                table: "snapshot_run",
                columns: new[] { "month", "finished_at" });

            migrationBuilder.CreateIndex(
                name: "ix_snapshot_run_started_at",
                schema: "reports",
                table: "snapshot_run",
                column: "started_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "department_month",
                schema: "reports");

            migrationBuilder.DropTable(
                name: "employment_month",
                schema: "reports");

            migrationBuilder.DropTable(
                name: "enterprise_month",
                schema: "reports");

            migrationBuilder.DropTable(
                name: "military_month",
                schema: "reports");

            migrationBuilder.DropTable(
                name: "position_month",
                schema: "reports");

            migrationBuilder.DropTable(
                name: "snapshot_run",
                schema: "reports");

            migrationBuilder.DropTable(
                name: "staffing_month",
                schema: "reports");

            migrationBuilder.DropTable(
                name: "vacancy_month",
                schema: "reports");
        }
    }
}
