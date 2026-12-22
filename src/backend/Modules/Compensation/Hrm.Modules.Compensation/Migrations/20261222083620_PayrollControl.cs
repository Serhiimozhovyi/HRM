using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Compensation.Migrations
{
    /// <inheritdoc />
    public partial class PayrollControl : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "long_absent",
                schema: "comp",
                table: "salary_month",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "payroll_import",
                schema: "comp",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    adapter = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    source = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    dry_run = table.Column<bool>(type: "boolean", nullable: false),
                    applied = table.Column<bool>(type: "boolean", nullable: false),
                    months = table.Column<DateOnly[]>(type: "date[]", nullable: false),
                    enterprise_ids = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    limited = table.Column<bool>(type: "boolean", nullable: false),
                    budget_rows = table.Column<int>(type: "integer", nullable: false),
                    accrual_rows = table.Column<int>(type: "integer", nullable: false),
                    replaced = table.Column<int>(type: "integer", nullable: false),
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
                    table.PrimaryKey("pk_payroll_import", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "payroll_line",
                schema: "comp",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    month = table.Column<DateOnly>(type: "date", nullable: false),
                    enterprise_id = table.Column<Guid>(type: "uuid", nullable: false),
                    department_id = table.Column<Guid>(type: "uuid", nullable: false),
                    position_id = table.Column<Guid>(type: "uuid", nullable: true),
                    article = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    rate = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: true),
                    people = table.Column<int>(type: "integer", nullable: true),
                    import_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_payroll_line", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "payroll_report",
                schema: "comp",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    month = table.Column<DateOnly>(type: "date", nullable: false),
                    enterprise_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    figures = table.Column<string>(type: "jsonb", nullable: false),
                    data_stamp = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    built_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    analysis_status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ai_task_id = table.Column<Guid>(type: "uuid", nullable: true),
                    analysis = table.Column<string>(type: "jsonb", nullable: true),
                    model = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    summary = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    summary_edited = table.Column<bool>(type: "boolean", nullable: false),
                    published_by = table.Column<Guid>(type: "uuid", nullable: true),
                    published_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_payroll_report", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_payroll_import_started_at",
                schema: "comp",
                table: "payroll_import",
                column: "started_at");

            migrationBuilder.CreateIndex(
                name: "ix_payroll_line_kind_month_enterprise_id_department_id_positio",
                schema: "comp",
                table: "payroll_line",
                columns: new[] { "kind", "month", "enterprise_id", "department_id", "position_id", "article" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "ix_payroll_report_enterprise_id_month",
                schema: "comp",
                table: "payroll_report",
                columns: new[] { "enterprise_id", "month" });

            migrationBuilder.CreateIndex(
                name: "ux_payroll_report_draft",
                schema: "comp",
                table: "payroll_report",
                columns: new[] { "month", "enterprise_id" },
                unique: true,
                filter: "status = 'draft'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "payroll_import",
                schema: "comp");

            migrationBuilder.DropTable(
                name: "payroll_line",
                schema: "comp");

            migrationBuilder.DropTable(
                name: "payroll_report",
                schema: "comp");

            migrationBuilder.DropColumn(
                name: "long_absent",
                schema: "comp",
                table: "salary_month");
        }
    }
}
