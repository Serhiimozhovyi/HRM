using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Onboarding.Migrations
{
    /// <inheritdoc />
    public partial class Offboarding : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_checklist_template_position_id_department_id",
                schema: "onboard",
                table: "checklist_template");

            migrationBuilder.AddColumn<string>(
                name: "process",
                schema: "onboard",
                table: "checklist_template",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "onboarding");

            migrationBuilder.AddColumn<string>(
                name: "process",
                schema: "onboard",
                table: "checklist_item",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "onboarding");

            migrationBuilder.CreateTable(
                name: "exit_case",
                schema: "onboard",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    onboarding_case_id = table.Column<Guid>(type: "uuid", nullable: true),
                    person_id = table.Column<Guid>(type: "uuid", nullable: true),
                    employment_id = table.Column<Guid>(type: "uuid", nullable: true),
                    leaver_name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    leaver_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    department_id = table.Column<Guid>(type: "uuid", nullable: false),
                    department_name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    position_id = table.Column<Guid>(type: "uuid", nullable: true),
                    position_name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    manager_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    template_id = table.Column<Guid>(type: "uuid", nullable: false),
                    last_day = table.Column<DateOnly>(type: "date", nullable: false),
                    notice_date = table.Column<DateOnly>(type: "date", nullable: true),
                    reason_category = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    reason_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    legal_basis = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    reason_comment = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    rehire = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true),
                    rehire_comment = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    rehire_by = table.Column<Guid>(type: "uuid", nullable: true),
                    rehire_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    manager_confirmed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    manager_confirmed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    order_ack_by = table.Column<Guid>(type: "uuid", nullable: true),
                    order_ack_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    settlement_ack_by = table.Column<Guid>(type: "uuid", nullable: true),
                    settlement_ack_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    account_deactivated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    account_deactivated_by_case = table.Column<bool>(type: "boolean", nullable: false),
                    org_end_date = table.Column<DateOnly>(type: "date", nullable: true),
                    last_day_reminded_for = table.Column<DateOnly>(type: "date", nullable: true),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cancel_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    cancelled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    purged_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_exit_case", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "reason_definition",
                schema: "onboard",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    category = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_reason_definition", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "exit_case_event",
                schema: "onboard",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    case_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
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
                    table.PrimaryKey("pk_exit_case_event", x => x.id);
                    table.ForeignKey(
                        name: "fk_exit_case_event_exit_case_case_id",
                        column: x => x.case_id,
                        principalSchema: "onboard",
                        principalTable: "exit_case",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "exit_interview",
                schema: "onboard",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    case_id = table.Column<Guid>(type: "uuid", nullable: false),
                    form_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    form_version = table.Column<int>(type: "integer", nullable: false),
                    respondent = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    author_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    entered_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    mode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    declined = table.Column<bool>(type: "boolean", nullable: false),
                    answers = table.Column<string>(type: "jsonb", nullable: false),
                    comment = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    submitted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    answers_purged_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_exit_interview", x => x.id);
                    table.ForeignKey(
                        name: "fk_exit_interview_exit_case_case_id",
                        column: x => x.case_id,
                        principalSchema: "onboard",
                        principalTable: "exit_case",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "exit_task",
                schema: "onboard",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    case_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: true),
                    phase = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    category = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    assignee_kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    assignee_role = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    assignee_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    offset_days = table.Column<int>(type: "integer", nullable: true),
                    due_date = table.Column<DateOnly>(type: "date", nullable: true),
                    due_manual = table.Column<bool>(type: "boolean", nullable: false),
                    process_step = table.Column<int>(type: "integer", nullable: true),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    requires_approval = table.Column<bool>(type: "boolean", nullable: false),
                    approved_by = table.Column<Guid>(type: "uuid", nullable: true),
                    approved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    done_by = table.Column<Guid>(type: "uuid", nullable: true),
                    done_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    comment = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    file_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reminded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    overdue_notified_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    escalated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_exit_task", x => x.id);
                    table.ForeignKey(
                        name: "fk_exit_task_exit_case_case_id",
                        column: x => x.case_id,
                        principalSchema: "onboard",
                        principalTable: "exit_case",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_checklist_template_process_position_id_department_id",
                schema: "onboard",
                table: "checklist_template",
                columns: new[] { "process", "position_id", "department_id" },
                unique: true,
                filter: "active")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "ix_exit_case_department_id",
                schema: "onboard",
                table: "exit_case",
                column: "department_id");

            migrationBuilder.CreateIndex(
                name: "ix_exit_case_employment_id",
                schema: "onboard",
                table: "exit_case",
                column: "employment_id",
                unique: true,
                filter: "employment_id is not null and status in ('in_progress', 'separated')");

            migrationBuilder.CreateIndex(
                name: "ix_exit_case_last_day",
                schema: "onboard",
                table: "exit_case",
                column: "last_day");

            migrationBuilder.CreateIndex(
                name: "ix_exit_case_leaver_user_id",
                schema: "onboard",
                table: "exit_case",
                column: "leaver_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_exit_case_manager_user_id",
                schema: "onboard",
                table: "exit_case",
                column: "manager_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_exit_case_onboarding_case_id",
                schema: "onboard",
                table: "exit_case",
                column: "onboarding_case_id",
                unique: true,
                filter: "onboarding_case_id is not null and status in ('in_progress', 'separated', 'closed')");

            migrationBuilder.CreateIndex(
                name: "ix_exit_case_status",
                schema: "onboard",
                table: "exit_case",
                column: "status");

            migrationBuilder.CreateIndex(
                name: "ix_exit_case_event_case_id_at",
                schema: "onboard",
                table: "exit_case_event",
                columns: new[] { "case_id", "at" });

            migrationBuilder.CreateIndex(
                name: "ix_exit_interview_case_id_form_code",
                schema: "onboard",
                table: "exit_interview",
                columns: new[] { "case_id", "form_code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_exit_task_assignee_user_id",
                schema: "onboard",
                table: "exit_task",
                column: "assignee_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_exit_task_case_id",
                schema: "onboard",
                table: "exit_task",
                column: "case_id");

            migrationBuilder.CreateIndex(
                name: "ix_exit_task_status_due_date",
                schema: "onboard",
                table: "exit_task",
                columns: new[] { "status", "due_date" });

            migrationBuilder.CreateIndex(
                name: "ix_reason_definition_code",
                schema: "onboard",
                table: "reason_definition",
                column: "code",
                unique: true);

            migrationBuilder.Sql(@"insert into onboard.checklist_template (id, name, is_default, active, process, created_at) values (md5('onboard.checklist_template:exit-default')::uuid, 'Звільнення за замовчуванням', true, true, 'offboarding', now()) on conflict (id) do nothing;");

            migrationBuilder.Sql(@"insert into onboard.checklist_item (id, template_id, phase, category, title, description, assignee_kind, assignee_role, offset_days, requires_approval, sort_order, process_step, process, created_at) values (md5('onboard.checklist_item:exit-default:1')::uuid, md5('onboard.checklist_template:exit-default')::uuid, 'before_last_day', 'hr_document', 'Заява працівника про звільнення', 'Додайте файл заяви; наказ оформлюється після підтвердження керівника.', 'role', 'hr_admin', -2, false, 1, 1, 'offboarding', now()) on conflict (id) do nothing;");

            migrationBuilder.Sql(@"insert into onboard.checklist_item (id, template_id, phase, category, title, description, assignee_kind, assignee_role, offset_days, requires_approval, sort_order, process_step, process, created_at) values (md5('onboard.checklist_item:exit-default:2')::uuid, md5('onboard.checklist_template:exit-default')::uuid, 'before_last_day', 'handover', 'Передати справи й документи', 'Передайте поточні справи, документи й доступи колезі; керівник погоджує.', 'leaver', null, -1, true, 2, null, 'offboarding', now()) on conflict (id) do nothing;");

            migrationBuilder.Sql(@"insert into onboard.checklist_item (id, template_id, phase, category, title, description, assignee_kind, assignee_role, offset_days, requires_approval, sort_order, process_step, process, created_at) values (md5('onboard.checklist_item:exit-default:3')::uuid, md5('onboard.checklist_template:exit-default')::uuid, 'before_last_day', 'asset_return', 'Повернути техніку, ключі, пропуск, спецодяг', 'Передайте майно ІТ й АГВ за актом.', 'leaver', null, -1, false, 3, null, 'offboarding', now()) on conflict (id) do nothing;");

            migrationBuilder.Sql(@"insert into onboard.checklist_item (id, template_id, phase, category, title, description, assignee_kind, assignee_role, offset_days, requires_approval, sort_order, process_step, process, created_at) values (md5('onboard.checklist_item:exit-default:4')::uuid, md5('onboard.checklist_template:exit-default')::uuid, 'before_last_day', 'exit_interview', 'Бесіда й анкета звільнення (exit interview)', 'HRBP проводить бесіду або приймає анкету працівника; за відмови позначте відмову.', 'role', 'hrbp', -1, false, 4, null, 'offboarding', now()) on conflict (id) do nothing;");

            migrationBuilder.Sql(@"insert into onboard.checklist_item (id, template_id, phase, category, title, description, assignee_kind, assignee_role, offset_days, requires_approval, sort_order, process_step, process, created_at) values (md5('onboard.checklist_item:exit-default:5')::uuid, md5('onboard.checklist_template:exit-default')::uuid, 'last_day', 'access_revoke', 'Закрити доступи до систем і пошти', 'Вимкнути доступи в 1С, CRM, пошті; за рішенням — переадресація пошти.', 'role', 'it_admin', 0, false, 5, null, 'offboarding', now()) on conflict (id) do nothing;");

            migrationBuilder.Sql(@"insert into onboard.checklist_item (id, template_id, phase, category, title, description, assignee_kind, assignee_role, offset_days, requires_approval, sort_order, process_step, process, created_at) values (md5('onboard.checklist_item:exit-default:6')::uuid, md5('onboard.checklist_template:exit-default')::uuid, 'last_day', 'asset_return', 'Прийняти техніку від працівника', 'Перевірити комплектність за актом.', 'role', 'it_admin', 0, false, 6, null, 'offboarding', now()) on conflict (id) do nothing;");

            migrationBuilder.Sql(@"insert into onboard.checklist_item (id, template_id, phase, category, title, description, assignee_kind, assignee_role, offset_days, requires_approval, sort_order, process_step, process, created_at) values (md5('onboard.checklist_item:exit-default:7')::uuid, md5('onboard.checklist_template:exit-default')::uuid, 'last_day', 'asset_return', 'Прийняти пропуск, ключі, спецодяг', 'Перевірити комплектність за актом.', 'role', 'facilities', 0, false, 7, null, 'offboarding', now()) on conflict (id) do nothing;");

            migrationBuilder.Sql(@"insert into onboard.checklist_item (id, template_id, phase, category, title, description, assignee_kind, assignee_role, offset_days, requires_approval, sort_order, process_step, process, created_at) values (md5('onboard.checklist_item:exit-default:8')::uuid, md5('onboard.checklist_template:exit-default')::uuid, 'last_day', 'handover', 'Підписати обхідний лист', 'Підтвердьте, що справи передано й претензій немає.', 'manager', null, 0, false, 8, null, 'offboarding', now()) on conflict (id) do nothing;");

            migrationBuilder.Sql(@"insert into onboard.checklist_item (id, template_id, phase, category, title, description, assignee_kind, assignee_role, offset_days, requires_approval, sort_order, process_step, process, created_at) values (md5('onboard.checklist_item:exit-default:9')::uuid, md5('onboard.checklist_template:exit-default')::uuid, 'after_last_day', 'settlement', 'Розрахунок і видача документів', 'Остаточний розрахунок, довідки, запис у трудовій; після цього підтвердіть розрахунок у справі.', 'role', 'hr_admin', 1, false, 9, 5, 'offboarding', now()) on conflict (id) do nothing;");

            migrationBuilder.Sql(@"insert into onboard.reason_definition (id, code, category, title, active, sort_order, created_at) values (md5('onboard.reason_definition:pay')::uuid, 'pay', 'voluntary', 'Вища оплата в іншій компанії', true, 1, now()) on conflict (id) do nothing;");

            migrationBuilder.Sql(@"insert into onboard.reason_definition (id, code, category, title, active, sort_order, created_at) values (md5('onboard.reason_definition:career')::uuid, 'career', 'voluntary', 'Кар''єрне зростання й розвиток', true, 2, now()) on conflict (id) do nothing;");

            migrationBuilder.Sql(@"insert into onboard.reason_definition (id, code, category, title, active, sort_order, created_at) values (md5('onboard.reason_definition:relocation')::uuid, 'relocation', 'voluntary', 'Переїзд', true, 3, now()) on conflict (id) do nothing;");

            migrationBuilder.Sql(@"insert into onboard.reason_definition (id, code, category, title, active, sort_order, created_at) values (md5('onboard.reason_definition:conditions')::uuid, 'conditions', 'voluntary', 'Умови й графік роботи', true, 4, now()) on conflict (id) do nothing;");

            migrationBuilder.Sql(@"insert into onboard.reason_definition (id, code, category, title, active, sort_order, created_at) values (md5('onboard.reason_definition:management')::uuid, 'management', 'voluntary', 'Відносини з керівництвом чи командою', true, 5, now()) on conflict (id) do nothing;");

            migrationBuilder.Sql(@"insert into onboard.reason_definition (id, code, category, title, active, sort_order, created_at) values (md5('onboard.reason_definition:workload')::uuid, 'workload', 'voluntary', 'Навантаження й вигорання', true, 6, now()) on conflict (id) do nothing;");

            migrationBuilder.Sql(@"insert into onboard.reason_definition (id, code, category, title, active, sort_order, created_at) values (md5('onboard.reason_definition:redundancy')::uuid, 'redundancy', 'involuntary', 'Скорочення штату', true, 7, now()) on conflict (id) do nothing;");

            migrationBuilder.Sql(@"insert into onboard.reason_definition (id, code, category, title, active, sort_order, created_at) values (md5('onboard.reason_definition:discipline')::uuid, 'discipline', 'involuntary', 'Порушення трудової дисципліни', true, 8, now()) on conflict (id) do nothing;");

            migrationBuilder.Sql(@"insert into onboard.reason_definition (id, code, category, title, active, sort_order, created_at) values (md5('onboard.reason_definition:mutual')::uuid, 'mutual', 'mutual', 'За угодою сторін', true, 9, now()) on conflict (id) do nothing;");

            migrationBuilder.Sql(@"insert into onboard.reason_definition (id, code, category, title, active, sort_order, created_at) values (md5('onboard.reason_definition:contract-end')::uuid, 'contract-end', 'fixed_term_end', 'Закінчення строку договору', true, 10, now()) on conflict (id) do nothing;");

            migrationBuilder.Sql(@"insert into onboard.reason_definition (id, code, category, title, active, sort_order, created_at) values (md5('onboard.reason_definition:probation-failed')::uuid, 'probation-failed', 'probation_failed', 'Не пройшов випробувальний термін', true, 11, now()) on conflict (id) do nothing;");

            migrationBuilder.Sql(@"insert into onboard.reason_definition (id, code, category, title, active, sort_order, created_at) values (md5('onboard.reason_definition:other')::uuid, 'other', 'other', 'Інша причина', true, 12, now()) on conflict (id) do nothing;");

            migrationBuilder.Sql(@"insert into onboard.form_template (id, code, version, title, respondent, questions, active, created_at) values (md5('onboard.form_template:exit-leaver:1')::uuid, 'exit-leaver', 1, 'Анкета працівника, що звільняється', 'leaver', '[{""key"": ""main_reason"", ""text"": ""Головна причина звільнення"", ""type"": ""reason"", ""required"": true}, {""key"": ""tasks"", ""text"": ""Зміст і завдання роботи"", ""type"": ""scale5"", ""required"": true}, {""key"": ""manager"", ""text"": ""Відносини з керівником"", ""type"": ""scale5"", ""required"": true}, {""key"": ""conditions"", ""text"": ""Умови праці й графік"", ""type"": ""scale5"", ""required"": true}, {""key"": ""pay"", ""text"": ""Оплата праці"", ""type"": ""scale5"", ""required"": true}, {""key"": ""growth"", ""text"": ""Розвиток і кар''єра"", ""type"": ""scale5"", ""required"": true}, {""key"": ""retain"", ""text"": ""Що могло б утримати вас"", ""type"": ""text"", ""required"": false}, {""key"": ""recommend"", ""text"": ""Чи порекомендували б ви компанію знайомим"", ""type"": ""yes_no"", ""required"": true}, {""key"": ""comment"", ""text"": ""Коментар"", ""type"": ""text"", ""required"": false}]'::jsonb, true, now()) on conflict (id) do nothing;");

            migrationBuilder.Sql(@"insert into onboard.form_template (id, code, version, title, respondent, questions, active, created_at) values (md5('onboard.form_template:exit-manager:1')::uuid, 'exit-manager', 1, 'Анкета керівника про звільнення', 'manager', '[{""key"": ""main_reason"", ""text"": ""Головна причина звільнення на думку керівника"", ""type"": ""reason"", ""required"": true}, {""key"": ""regrettable"", ""text"": ""Чи хотіли б ви втримати працівника"", ""type"": ""yes_no"", ""required"": true}, {""key"": ""handover"", ""text"": ""Якість передачі справ"", ""type"": ""scale5"", ""required"": true}, {""key"": ""comment"", ""text"": ""Коментар"", ""type"": ""text"", ""required"": false}]'::jsonb, true, now()) on conflict (id) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("delete from onboard.form_template where code in ('exit-leaver', 'exit-manager');");
            migrationBuilder.Sql("delete from onboard.checklist_item where process = 'offboarding';");
            migrationBuilder.Sql("delete from onboard.checklist_template where process = 'offboarding';");
            migrationBuilder.DropTable(
                name: "exit_case_event",
                schema: "onboard");

            migrationBuilder.DropTable(
                name: "exit_interview",
                schema: "onboard");

            migrationBuilder.DropTable(
                name: "exit_task",
                schema: "onboard");

            migrationBuilder.DropTable(
                name: "reason_definition",
                schema: "onboard");

            migrationBuilder.DropTable(
                name: "exit_case",
                schema: "onboard");

            migrationBuilder.DropIndex(
                name: "ix_checklist_template_process_position_id_department_id",
                schema: "onboard",
                table: "checklist_template");

            migrationBuilder.DropColumn(
                name: "process",
                schema: "onboard",
                table: "checklist_template");

            migrationBuilder.DropColumn(
                name: "process",
                schema: "onboard",
                table: "checklist_item");

            migrationBuilder.CreateIndex(
                name: "ix_checklist_template_position_id_department_id",
                schema: "onboard",
                table: "checklist_template",
                columns: new[] { "position_id", "department_id" },
                unique: true,
                filter: "active")
                .Annotation("Npgsql:NullsDistinct", false);
        }
    }
}
