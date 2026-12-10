using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.HrAdmin.Migrations
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "hradmin");

            migrationBuilder.CreateSequence(
                name: "hr_request_number_seq",
                schema: "hradmin");

            migrationBuilder.CreateTable(
                name: "request_type",
                schema: "hradmin",
                columns: table => new
                {
                    code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    category = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    decide_permission = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    visibility = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    subject = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    fulfilment = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    feature_key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    sla_days = table.Column<int>(type: "integer", nullable: false),
                    form_version = table.Column<int>(type: "integer", nullable: false),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_request_type", x => x.code);
                });

            migrationBuilder.CreateTable(
                name: "hr_request",
                schema: "hradmin",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<long>(type: "bigint", nullable: false, defaultValueSql: "nextval('hradmin.hr_request_number_seq')"),
                    type_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    form_version = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    initiator_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    department_id = table.Column<Guid>(type: "uuid", nullable: false),
                    department_name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    subject_person_id = table.Column<Guid>(type: "uuid", nullable: true),
                    subject_employment_id = table.Column<Guid>(type: "uuid", nullable: true),
                    subject_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    subject_name = table.Column<string>(type: "text", nullable: false),
                    position_name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    effective_date = table.Column<DateOnly>(type: "date", nullable: true),
                    payload = table.Column<string>(type: "text", nullable: false),
                    process_run_id = table.Column<Guid>(type: "uuid", nullable: true),
                    engine = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    handler_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    awaiting = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    submitted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    due_on = table.Column<DateOnly>(type: "date", nullable: true),
                    outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    decided_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    decision_comment = table.Column<string>(type: "text", nullable: false),
                    done_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    done_by = table.Column<Guid>(type: "uuid", nullable: true),
                    done_note = table.Column<string>(type: "text", nullable: false),
                    cancelled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cancelled_by = table.Column<Guid>(type: "uuid", nullable: true),
                    cancel_reason = table.Column<string>(type: "text", nullable: false),
                    copied_from_id = table.Column<Guid>(type: "uuid", nullable: true),
                    purged_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_hr_request", x => x.id);
                    table.ForeignKey(
                        name: "fk_hr_request_request_type_type_code",
                        column: x => x.type_code,
                        principalSchema: "hradmin",
                        principalTable: "request_type",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "hr_request_comment",
                schema: "hradmin",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    author_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    @internal = table.Column<bool>(name: "internal", type: "boolean", nullable: false),
                    body = table.Column<string>(type: "text", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_hr_request_comment", x => x.id);
                    table.ForeignKey(
                        name: "fk_hr_request_comment_hr_request_request_id",
                        column: x => x.request_id,
                        principalSchema: "hradmin",
                        principalTable: "hr_request",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "hr_request_event",
                schema: "hradmin",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    from_status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    to_status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    data = table.Column<string>(type: "jsonb", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_hr_request_event", x => x.id);
                    table.ForeignKey(
                        name: "fk_hr_request_event_hr_request_request_id",
                        column: x => x.request_id,
                        principalSchema: "hradmin",
                        principalTable: "hr_request",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "hr_request_file",
                schema: "hradmin",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    file_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    added_by = table.Column<Guid>(type: "uuid", nullable: false),
                    added_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_hr_request_file", x => x.id);
                    table.ForeignKey(
                        name: "fk_hr_request_file_hr_request_request_id",
                        column: x => x.request_id,
                        principalSchema: "hradmin",
                        principalTable: "hr_request",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_hr_request_handler_user_id_status",
                schema: "hradmin",
                table: "hr_request",
                columns: new[] { "handler_user_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_hr_request_initiator_user_id_status",
                schema: "hradmin",
                table: "hr_request",
                columns: new[] { "initiator_user_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_hr_request_number",
                schema: "hradmin",
                table: "hr_request",
                column: "number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_hr_request_process_run_id",
                schema: "hradmin",
                table: "hr_request",
                column: "process_run_id",
                unique: true,
                filter: "process_run_id is not null");

            migrationBuilder.CreateIndex(
                name: "ix_hr_request_status_department_id",
                schema: "hradmin",
                table: "hr_request",
                columns: new[] { "status", "department_id" });

            migrationBuilder.CreateIndex(
                name: "ix_hr_request_subject_person_id",
                schema: "hradmin",
                table: "hr_request",
                column: "subject_person_id");

            migrationBuilder.CreateIndex(
                name: "ix_hr_request_type_code",
                schema: "hradmin",
                table: "hr_request",
                column: "type_code");

            migrationBuilder.CreateIndex(
                name: "ix_hr_request_comment_request_id",
                schema: "hradmin",
                table: "hr_request_comment",
                column: "request_id");

            migrationBuilder.CreateIndex(
                name: "ix_hr_request_event_request_id_at",
                schema: "hradmin",
                table: "hr_request_event",
                columns: new[] { "request_id", "at" });

            migrationBuilder.CreateIndex(
                name: "ix_hr_request_file_request_id_file_id",
                schema: "hradmin",
                table: "hr_request_file",
                columns: new[] { "request_id", "file_id" },
                unique: true);

            migrationBuilder.Sql(@"insert into hradmin.request_type (code, name, description, category, decide_permission, visibility, subject, fulfilment, feature_key, sla_days, form_version, sort_order, active) values ('transfer', 'Переведення', 'Переведення працівника в інший підрозділ чи на іншу посаду.', 'pay', 'hradmin.request.decide-pay', 'restricted', 'required', 'manual', 'hr-requests.pay', 5, 1, 1, true) on conflict (code) do nothing;");

            migrationBuilder.Sql(@"insert into hradmin.request_type (code, name, description, category, decide_permission, visibility, subject, fulfilment, feature_key, sla_days, form_version, sort_order, active) values ('salary_change', 'Зміна окладу', 'Зміна окладу працівника.', 'pay', 'hradmin.request.decide-pay', 'restricted', 'required', 'manual', 'hr-requests.pay', 5, 1, 2, true) on conflict (code) do nothing;");

            migrationBuilder.Sql(@"insert into hradmin.request_type (code, name, description, category, decide_permission, visibility, subject, fulfilment, feature_key, sla_days, form_version, sort_order, active) values ('allowance', 'Доплата чи премія', 'Доплата за суміщення, розширення зони, виконання обов''язків або разова премія.', 'pay', 'hradmin.request.decide-pay', 'restricted', 'required', 'manual', 'hr-requests.pay', 5, 1, 3, true) on conflict (code) do nothing;");

            migrationBuilder.Sql(@"insert into hradmin.request_type (code, name, description, category, decide_permission, visibility, subject, fulfilment, feature_key, sla_days, form_version, sort_order, active) values ('training', 'Навчання', 'Навчання працівника: програма чи курс, провайдер, формат, дати.', 'development', 'hradmin.request.decide-development', 'scope', 'required', 'manual', null, 5, 1, 4, true) on conflict (code) do nothing;");

            migrationBuilder.Sql(@"insert into hradmin.request_type (code, name, description, category, decide_permission, visibility, subject, fulfilment, feature_key, sla_days, form_version, sort_order, active) values ('reserve', 'Кадровий резерв', 'Включення працівника до кадрового резерву на цільову посаду.', 'development', 'hradmin.request.decide-development', 'scope', 'required', 'manual', null, 10, 1, 5, true) on conflict (code) do nothing;");

            migrationBuilder.Sql(@"insert into hradmin.request_type (code, name, description, category, decide_permission, visibility, subject, fulfilment, feature_key, sla_days, form_version, sort_order, active) values ('mentor', 'Наставник', 'Призначення наставника працівнику поза адаптацією.', 'development', 'hradmin.request.decide-development', 'scope', 'required', 'manual', null, 5, 1, 6, true) on conflict (code) do nothing;");

            migrationBuilder.Sql(@"insert into hradmin.request_type (code, name, description, category, decide_permission, visibility, subject, fulfilment, feature_key, sla_days, form_version, sort_order, active) values ('dismissal', 'Звільнення', 'Запит на звільнення: після погодження HR створюється справа звільнення.', 'hr', 'hradmin.request.decide', 'restricted', 'required', 'offboarding', 'hr-requests.dismissal', 2, 1, 7, true) on conflict (code) do nothing;");

            migrationBuilder.Sql(@"insert into hradmin.request_type (code, name, description, category, decide_permission, visibility, subject, fulfilment, feature_key, sla_days, form_version, sort_order, active) values ('hr_question', 'Інше питання до HR', 'Питання до HR: документи, графік, оргструктура, консультація.', 'hr', 'hradmin.request.decide', 'scope', 'optional', 'manual', null, 3, 1, 8, true) on conflict (code) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "hr_request_comment",
                schema: "hradmin");

            migrationBuilder.DropTable(
                name: "hr_request_event",
                schema: "hradmin");

            migrationBuilder.DropTable(
                name: "hr_request_file",
                schema: "hradmin");

            migrationBuilder.DropTable(
                name: "hr_request",
                schema: "hradmin");

            migrationBuilder.DropTable(
                name: "request_type",
                schema: "hradmin");

            migrationBuilder.DropSequence(
                name: "hr_request_number_seq",
                schema: "hradmin");
        }
    }
}
