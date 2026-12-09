using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Onboarding.Migrations
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "onboard");

            migrationBuilder.CreateTable(
                name: "checklist_template",
                schema: "onboard",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    position_id = table.Column<Guid>(type: "uuid", nullable: true),
                    position_name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    department_id = table.Column<Guid>(type: "uuid", nullable: true),
                    is_default = table.Column<bool>(type: "boolean", nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_checklist_template", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "checkpoint_definition",
                schema: "onboard",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    day = table.Column<int>(type: "integer", nullable: false),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    meeting_with = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    forms = table.Column<List<string>>(type: "text[]", nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_checkpoint_definition", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "form_template",
                schema: "onboard",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    respondent = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    questions = table.Column<string>(type: "jsonb", nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_form_template", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "onboarding_case",
                schema: "onboard",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    application_id = table.Column<Guid>(type: "uuid", nullable: true),
                    candidate_id = table.Column<Guid>(type: "uuid", nullable: true),
                    person_id = table.Column<Guid>(type: "uuid", nullable: true),
                    newcomer_name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    personal_email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: true),
                    work_email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: true),
                    work_email_norm = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: true),
                    newcomer_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    department_id = table.Column<Guid>(type: "uuid", nullable: false),
                    department_name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    staffing_unit_id = table.Column<Guid>(type: "uuid", nullable: true),
                    position_id = table.Column<Guid>(type: "uuid", nullable: true),
                    position_name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    manager_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    mentor_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    template_id = table.Column<Guid>(type: "uuid", nullable: false),
                    start_date = table.Column<DateOnly>(type: "date", nullable: true),
                    first_day_time = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                    work_address = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    meet_by = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    probation_end_date = table.Column<DateOnly>(type: "date", nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    paper_mode = table.Column<bool>(type: "boolean", nullable: false),
                    position_check = table.Column<bool>(type: "boolean", nullable: false),
                    welcome_sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    welcome_version = table.Column<int>(type: "integer", nullable: false),
                    welcome_fingerprint = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    cancel_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    cancelled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    purged_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    decision_reminded_days = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_onboarding_case", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "checklist_item",
                schema: "onboard",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    template_id = table.Column<Guid>(type: "uuid", nullable: false),
                    phase = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    category = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    assignee_kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    assignee_role = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    offset_days = table.Column<int>(type: "integer", nullable: true),
                    requires_approval = table.Column<bool>(type: "boolean", nullable: false),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    process_step = table.Column<int>(type: "integer", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_checklist_item", x => x.id);
                    table.ForeignKey(
                        name: "fk_checklist_item_checklist_template_template_id",
                        column: x => x.template_id,
                        principalSchema: "onboard",
                        principalTable: "checklist_template",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "case_event",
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
                    table.PrimaryKey("pk_case_event", x => x.id);
                    table.ForeignKey(
                        name: "fk_case_event_onboarding_case_case_id",
                        column: x => x.case_id,
                        principalSchema: "onboard",
                        principalTable: "onboarding_case",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "case_task",
                schema: "onboard",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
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
                    escalated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_case_task", x => x.id);
                    table.ForeignKey(
                        name: "fk_case_task_onboarding_case_case_id",
                        column: x => x.case_id,
                        principalSchema: "onboard",
                        principalTable: "onboarding_case",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "checkpoint",
                schema: "onboard",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    case_id = table.Column<Guid>(type: "uuid", nullable: false),
                    definition_id = table.Column<Guid>(type: "uuid", nullable: false),
                    day = table.Column<int>(type: "integer", nullable: false),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    meeting_with = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    forms = table.Column<List<string>>(type: "text[]", nullable: false),
                    due_date = table.Column<DateOnly>(type: "date", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    meeting_held_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    meeting_marked_by = table.Column<Guid>(type: "uuid", nullable: true),
                    meeting_comment = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    due_notified_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    missed_notified_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_checkpoint", x => x.id);
                    table.ForeignKey(
                        name: "fk_checkpoint_onboarding_case_case_id",
                        column: x => x.case_id,
                        principalSchema: "onboard",
                        principalTable: "onboarding_case",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "probation_decision",
                schema: "onboard",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    case_id = table.Column<Guid>(type: "uuid", nullable: false),
                    decision = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    previous_end_date = table.Column<DateOnly>(type: "date", nullable: true),
                    new_end_date = table.Column<DateOnly>(type: "date", nullable: true),
                    readiness = table.Column<int>(type: "integer", nullable: true),
                    comment = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    decided_by = table.Column<Guid>(type: "uuid", nullable: false),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    order_task_id = table.Column<Guid>(type: "uuid", nullable: true),
                    hr_ack_by = table.Column<Guid>(type: "uuid", nullable: true),
                    hr_ack_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    hr_ack_file_id = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_probation_decision", x => x.id);
                    table.ForeignKey(
                        name: "fk_probation_decision_onboarding_case_case_id",
                        column: x => x.case_id,
                        principalSchema: "onboard",
                        principalTable: "onboarding_case",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "form_response",
                schema: "onboard",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    case_id = table.Column<Guid>(type: "uuid", nullable: false),
                    checkpoint_id = table.Column<Guid>(type: "uuid", nullable: false),
                    form_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    form_version = table.Column<int>(type: "integer", nullable: false),
                    respondent = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    author_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    entered_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    on_paper = table.Column<bool>(type: "boolean", nullable: false),
                    answers = table.Column<string>(type: "jsonb", nullable: false),
                    comment = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    submitted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_form_response", x => x.id);
                    table.ForeignKey(
                        name: "fk_form_response_checkpoint_checkpoint_id",
                        column: x => x.checkpoint_id,
                        principalSchema: "onboard",
                        principalTable: "checkpoint",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_case_event_case_id_at",
                schema: "onboard",
                table: "case_event",
                columns: new[] { "case_id", "at" });

            migrationBuilder.CreateIndex(
                name: "ix_case_task_assignee_user_id",
                schema: "onboard",
                table: "case_task",
                column: "assignee_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_case_task_case_id",
                schema: "onboard",
                table: "case_task",
                column: "case_id");

            migrationBuilder.CreateIndex(
                name: "ix_case_task_status_due_date",
                schema: "onboard",
                table: "case_task",
                columns: new[] { "status", "due_date" });

            migrationBuilder.CreateIndex(
                name: "ix_checklist_item_template_id",
                schema: "onboard",
                table: "checklist_item",
                column: "template_id");

            migrationBuilder.CreateIndex(
                name: "ix_checklist_template_position_id_department_id",
                schema: "onboard",
                table: "checklist_template",
                columns: new[] { "position_id", "department_id" },
                unique: true,
                filter: "active")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "ix_checkpoint_case_id",
                schema: "onboard",
                table: "checkpoint",
                column: "case_id");

            migrationBuilder.CreateIndex(
                name: "ix_checkpoint_status_due_date",
                schema: "onboard",
                table: "checkpoint",
                columns: new[] { "status", "due_date" });

            migrationBuilder.CreateIndex(
                name: "ix_checkpoint_definition_day",
                schema: "onboard",
                table: "checkpoint_definition",
                column: "day",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_form_response_case_id",
                schema: "onboard",
                table: "form_response",
                column: "case_id");

            migrationBuilder.CreateIndex(
                name: "ix_form_response_checkpoint_id_form_code",
                schema: "onboard",
                table: "form_response",
                columns: new[] { "checkpoint_id", "form_code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_form_template_code_version",
                schema: "onboard",
                table: "form_template",
                columns: new[] { "code", "version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_onboarding_case_application_id",
                schema: "onboard",
                table: "onboarding_case",
                column: "application_id",
                unique: true,
                filter: "application_id is not null");

            migrationBuilder.CreateIndex(
                name: "ix_onboarding_case_department_id",
                schema: "onboard",
                table: "onboarding_case",
                column: "department_id");

            migrationBuilder.CreateIndex(
                name: "ix_onboarding_case_manager_user_id",
                schema: "onboard",
                table: "onboarding_case",
                column: "manager_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_onboarding_case_mentor_user_id",
                schema: "onboard",
                table: "onboarding_case",
                column: "mentor_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_onboarding_case_newcomer_user_id",
                schema: "onboard",
                table: "onboarding_case",
                column: "newcomer_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_onboarding_case_start_date",
                schema: "onboard",
                table: "onboarding_case",
                column: "start_date");

            migrationBuilder.CreateIndex(
                name: "ix_onboarding_case_status",
                schema: "onboard",
                table: "onboarding_case",
                column: "status");

            migrationBuilder.CreateIndex(
                name: "ix_onboarding_case_work_email_norm",
                schema: "onboard",
                table: "onboarding_case",
                column: "work_email_norm",
                filter: "work_email_norm is not null");

            migrationBuilder.CreateIndex(
                name: "ix_probation_decision_case_id",
                schema: "onboard",
                table: "probation_decision",
                column: "case_id");
        
            // -- Довідники за замовчуванням (TDD «Шаблон за замовчуванням», «Анкети за замовчуванням»): припущення, підтвердити. Ідемпотентно.
            migrationBuilder.Sql(@"insert into onboard.checklist_template (id, name, is_default, active, created_at) values (md5('onboard.checklist_template:default')::uuid, 'За замовчуванням', true, true, now()) on conflict (id) do nothing;");
            migrationBuilder.Sql(@"insert into onboard.checklist_item (id, template_id, phase, category, title, description, assignee_kind, assignee_role, offset_days, requires_approval, sort_order, process_step, created_at) values (md5('onboard.checklist_item:default:1')::uuid, md5('onboard.checklist_template:default')::uuid, 'preboarding', 'hr_document', 'Вказати дату виходу, адресу, хто зустріне', 'Дата виходу, час, адреса й контакт для welcome-листа.', 'role', 'hr_admin', null, false, 1, null, now()) on conflict (id) do nothing;");
            migrationBuilder.Sql(@"insert into onboard.checklist_item (id, template_id, phase, category, title, description, assignee_kind, assignee_role, offset_days, requires_approval, sort_order, process_step, created_at) values (md5('onboard.checklist_item:default:2')::uuid, md5('onboard.checklist_template:default')::uuid, 'preboarding', 'hr_document', 'Внести фізособу й наказ у 1С (вручну)', 'Ручний крок до підключення 1С (ADR-0008).', 'role', 'hr_admin', -3, false, 2, 4, now()) on conflict (id) do nothing;");
            migrationBuilder.Sql(@"insert into onboard.checklist_item (id, template_id, phase, category, title, description, assignee_kind, assignee_role, offset_days, requires_approval, sort_order, process_step, created_at) values (md5('onboard.checklist_item:default:3')::uuid, md5('onboard.checklist_template:default')::uuid, 'preboarding', 'hr_document', 'Підписання в DocNet (вручну)', 'Ручний крок до підключення DocNet (ADR-0011).', 'role', 'hr_admin', -1, false, 3, 5, now()) on conflict (id) do nothing;");
            migrationBuilder.Sql(@"insert into onboard.checklist_item (id, template_id, phase, category, title, description, assignee_kind, assignee_role, offset_days, requires_approval, sort_order, process_step, created_at) values (md5('onboard.checklist_item:default:4')::uuid, md5('onboard.checklist_template:default')::uuid, 'preboarding', 'account', 'Обліковий запис і пошта', 'При виконанні вкажіть робочий email новачка.', 'role', 'it_admin', -2, false, 4, 6, now()) on conflict (id) do nothing;");
            migrationBuilder.Sql(@"insert into onboard.checklist_item (id, template_id, phase, category, title, description, assignee_kind, assignee_role, offset_days, requires_approval, sort_order, process_step, created_at) values (md5('onboard.checklist_item:default:5')::uuid, md5('onboard.checklist_template:default')::uuid, 'preboarding', 'equipment', 'Ноутбук / техніка за посадою', null, 'role', 'it_admin', -2, false, 5, 6, now()) on conflict (id) do nothing;");
            migrationBuilder.Sql(@"insert into onboard.checklist_item (id, template_id, phase, category, title, description, assignee_kind, assignee_role, offset_days, requires_approval, sort_order, process_step, created_at) values (md5('onboard.checklist_item:default:6')::uuid, md5('onboard.checklist_template:default')::uuid, 'preboarding', 'access', 'Доступ до 1С / CRM за посадою', 'Потрібне погодження керівника.', 'role', 'it_admin', -1, true, 6, 6, now()) on conflict (id) do nothing;");
            migrationBuilder.Sql(@"insert into onboard.checklist_item (id, template_id, phase, category, title, description, assignee_kind, assignee_role, offset_days, requires_approval, sort_order, process_step, created_at) values (md5('onboard.checklist_item:default:7')::uuid, md5('onboard.checklist_template:default')::uuid, 'preboarding', 'workplace', 'Робоче місце, пропуск, спецодяг', null, 'role', 'facilities', -1, false, 7, 6, now()) on conflict (id) do nothing;");
            migrationBuilder.Sql(@"insert into onboard.checklist_item (id, template_id, phase, category, title, description, assignee_kind, assignee_role, offset_days, requires_approval, sort_order, process_step, created_at) values (md5('onboard.checklist_item:default:8')::uuid, md5('onboard.checklist_template:default')::uuid, 'preboarding', 'other', 'Призначити наставника', null, 'manager', null, -5, false, 8, null, now()) on conflict (id) do nothing;");
            migrationBuilder.Sql(@"insert into onboard.checklist_item (id, template_id, phase, category, title, description, assignee_kind, assignee_role, offset_days, requires_approval, sort_order, process_step, created_at) values (md5('onboard.checklist_item:default:9')::uuid, md5('onboard.checklist_template:default')::uuid, 'first_day', 'hr_document', 'Посадова інструкція: ознайомити', 'Додайте файл з підписом ознайомлення.', 'role', 'hr_admin', 0, false, 9, 7, now()) on conflict (id) do nothing;");
            migrationBuilder.Sql(@"insert into onboard.checklist_item (id, template_id, phase, category, title, description, assignee_kind, assignee_role, offset_days, requires_approval, sort_order, process_step, created_at) values (md5('onboard.checklist_item:default:10')::uuid, md5('onboard.checklist_template:default')::uuid, 'first_day', 'meeting', 'Знайомство з командою, welcome-пакет', null, 'mentor', null, 0, false, 10, null, now()) on conflict (id) do nothing;");
            migrationBuilder.Sql(@"insert into onboard.checklist_item (id, template_id, phase, category, title, description, assignee_kind, assignee_role, offset_days, requires_approval, sort_order, process_step, created_at) values (md5('onboard.checklist_item:default:11')::uuid, md5('onboard.checklist_template:default')::uuid, 'probation', 'other', 'План задач на випробувальний термін: 3–5 цілей', null, 'manager', null, 3, false, 11, null, now()) on conflict (id) do nothing;");
            migrationBuilder.Sql(@"insert into onboard.checkpoint_definition (id, day, title, meeting_with, forms, active, created_at) values (md5('onboard.checkpoint_definition:1')::uuid, 1, 'Перший день', 'mentor', array[]::text[], true, now()) on conflict (id) do nothing;");
            migrationBuilder.Sql(@"insert into onboard.checkpoint_definition (id, day, title, meeting_with, forms, active, created_at) values (md5('onboard.checkpoint_definition:3')::uuid, 3, 'Зустріч з наставником', 'mentor', array[]::text[], true, now()) on conflict (id) do nothing;");
            migrationBuilder.Sql(@"insert into onboard.checkpoint_definition (id, day, title, meeting_with, forms, active, created_at) values (md5('onboard.checkpoint_definition:7')::uuid, 7, 'Перший тиждень', null, array['employee-7']::text[], true, now()) on conflict (id) do nothing;");
            migrationBuilder.Sql(@"insert into onboard.checkpoint_definition (id, day, title, meeting_with, forms, active, created_at) values (md5('onboard.checkpoint_definition:30')::uuid, 30, 'Підсумок першого місяця', 'manager', array['employee-30','manager-30']::text[], true, now()) on conflict (id) do nothing;");
            migrationBuilder.Sql(@"insert into onboard.checkpoint_definition (id, day, title, meeting_with, forms, active, created_at) values (md5('onboard.checkpoint_definition:90')::uuid, 90, 'Підсумок випробувального терміну', 'manager', array['manager-final','employee-final']::text[], true, now()) on conflict (id) do nothing;");
            migrationBuilder.Sql(@"insert into onboard.form_template (id, code, version, title, respondent, questions, active, created_at) values (md5('onboard.form_template:employee-7:1')::uuid, 'employee-7', 1, 'Анкета працівника: перший тиждень', 'employee', '[{""key"": ""duties_clear"", ""text"": ""Мої обов''язки зрозумілі"", ""type"": ""scale5"", ""required"": true}, {""key"": ""tools"", ""text"": ""Маю потрібні інструменти"", ""type"": ""scale5"", ""required"": true}, {""key"": ""mentor_support"", ""text"": ""Підтримка наставника"", ""type"": ""scale5"", ""required"": true}, {""key"": ""blockers"", ""text"": ""Що заважає працювати"", ""type"": ""text"", ""required"": true}, {""key"": ""comment"", ""text"": ""Коментар"", ""type"": ""text"", ""required"": false}]'::jsonb, true, now()) on conflict (id) do nothing;");
            migrationBuilder.Sql(@"insert into onboard.form_template (id, code, version, title, respondent, questions, active, created_at) values (md5('onboard.form_template:employee-30:1')::uuid, 'employee-30', 1, 'Анкета працівника: перший місяць', 'employee', '[{""key"": ""duties"", ""text"": ""Розуміння обов''язків"", ""type"": ""scale5"", ""required"": true}, {""key"": ""quality"", ""text"": ""Якість роботи"", ""type"": ""scale5"", ""required"": true}, {""key"": ""pace"", ""text"": ""Темп роботи"", ""type"": ""scale5"", ""required"": true}, {""key"": ""teamwork"", ""text"": ""Взаємодія з командою"", ""type"": ""scale5"", ""required"": true}, {""key"": ""comment"", ""text"": ""Коментар"", ""type"": ""text"", ""required"": false}]'::jsonb, true, now()) on conflict (id) do nothing;");
            migrationBuilder.Sql(@"insert into onboard.form_template (id, code, version, title, respondent, questions, active, created_at) values (md5('onboard.form_template:manager-30:1')::uuid, 'manager-30', 1, 'Оцінка керівника: перший місяць', 'manager', '[{""key"": ""duties"", ""text"": ""Розуміння обов''язків"", ""type"": ""scale5"", ""required"": true}, {""key"": ""quality"", ""text"": ""Якість роботи"", ""type"": ""scale5"", ""required"": true}, {""key"": ""pace"", ""text"": ""Темп роботи"", ""type"": ""scale5"", ""required"": true}, {""key"": ""teamwork"", ""text"": ""Взаємодія з командою"", ""type"": ""scale5"", ""required"": true}, {""key"": ""comment"", ""text"": ""Коментар"", ""type"": ""text"", ""required"": false}]'::jsonb, true, now()) on conflict (id) do nothing;");
            migrationBuilder.Sql(@"insert into onboard.form_template (id, code, version, title, respondent, questions, active, created_at) values (md5('onboard.form_template:manager-final:1')::uuid, 'manager-final', 1, 'Оцінка керівника: підсумок випробувального терміну', 'manager', '[{""key"": ""duties"", ""text"": ""Розуміння обов''язків"", ""type"": ""scale5"", ""required"": true}, {""key"": ""quality"", ""text"": ""Якість роботи"", ""type"": ""scale5"", ""required"": true}, {""key"": ""pace"", ""text"": ""Темп роботи"", ""type"": ""scale5"", ""required"": true}, {""key"": ""teamwork"", ""text"": ""Взаємодія з командою"", ""type"": ""scale5"", ""required"": true}, {""key"": ""readiness"", ""text"": ""Готовність до самостійної роботи"", ""type"": ""scale5"", ""required"": true}, {""key"": ""recommendation"", ""text"": ""Рекомендація"", ""type"": ""text"", ""required"": true}]'::jsonb, true, now()) on conflict (id) do nothing;");
            migrationBuilder.Sql(@"insert into onboard.form_template (id, code, version, title, respondent, questions, active, created_at) values (md5('onboard.form_template:employee-final:1')::uuid, 'employee-final', 1, 'Анкета працівника: підсумок випробувального терміну', 'employee', '[{""key"": ""duties"", ""text"": ""Розуміння обов''язків"", ""type"": ""scale5"", ""required"": true}, {""key"": ""quality"", ""text"": ""Якість роботи"", ""type"": ""scale5"", ""required"": true}, {""key"": ""pace"", ""text"": ""Темп роботи"", ""type"": ""scale5"", ""required"": true}, {""key"": ""teamwork"", ""text"": ""Взаємодія з командою"", ""type"": ""scale5"", ""required"": true}, {""key"": ""comment"", ""text"": ""Коментар"", ""type"": ""text"", ""required"": false}]'::jsonb, true, now()) on conflict (id) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "case_event",
                schema: "onboard");

            migrationBuilder.DropTable(
                name: "case_task",
                schema: "onboard");

            migrationBuilder.DropTable(
                name: "checklist_item",
                schema: "onboard");

            migrationBuilder.DropTable(
                name: "checkpoint_definition",
                schema: "onboard");

            migrationBuilder.DropTable(
                name: "form_response",
                schema: "onboard");

            migrationBuilder.DropTable(
                name: "form_template",
                schema: "onboard");

            migrationBuilder.DropTable(
                name: "probation_decision",
                schema: "onboard");

            migrationBuilder.DropTable(
                name: "checklist_template",
                schema: "onboard");

            migrationBuilder.DropTable(
                name: "checkpoint",
                schema: "onboard");

            migrationBuilder.DropTable(
                name: "onboarding_case",
                schema: "onboard");
        }
    }
}
