using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Veterans.Migrations
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "veterans");

            migrationBuilder.CreateSequence(
                name: "case_code",
                schema: "veterans");

            migrationBuilder.CreateSequence(
                name: "request_number",
                schema: "veterans");

            migrationBuilder.CreateTable(
                name: "reminder_step",
                schema: "veterans",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    subject_key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    due_on = table.Column<DateOnly>(type: "date", nullable: false),
                    recipient_user_id = table.Column<Guid>(type: "uuid", nullable: false),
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
                });

            migrationBuilder.CreateTable(
                name: "veteran_case",
                schema: "veterans",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<long>(type: "bigint", nullable: false, defaultValueSql: "nextval('veterans.case_code')"),
                    person_id = table.Column<Guid>(type: "uuid", nullable: false),
                    department_id = table.Column<Guid>(type: "uuid", nullable: true),
                    category = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    stage = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    coordinator_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    opened_on = table.Column<DateOnly>(type: "date", nullable: false),
                    closed_on = table.Column<DateOnly>(type: "date", nullable: true),
                    close_reason = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    consent_given_on = table.Column<DateOnly>(type: "date", nullable: false),
                    preferred_contact = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    next_meeting_on = table.Column<DateOnly>(type: "date", nullable: true),
                    subscribe_posts = table.Column<bool>(type: "boolean", nullable: false),
                    delivery_email = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    employment_ended_on = table.Column<DateOnly>(type: "date", nullable: true),
                    source = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_veteran_case", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "case_event",
                schema: "veterans",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    case_id = table.Column<Guid>(type: "uuid", nullable: false),
                    request_id = table.Column<Guid>(type: "uuid", nullable: true),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    data = table.Column<string>(type: "text", nullable: false),
                    created_with_key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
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
                        name: "fk_case_event_veteran_case_case_id",
                        column: x => x.case_id,
                        principalSchema: "veterans",
                        principalTable: "veteran_case",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "support_request",
                schema: "veterans",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    case_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<long>(type: "bigint", nullable: false, defaultValueSql: "nextval('veterans.request_number')"),
                    topic = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    title = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    opened_on = table.Column<DateOnly>(type: "date", nullable: false),
                    closed_on = table.Column<DateOnly>(type: "date", nullable: true),
                    outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    next_action_text = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    next_action_assignee_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    next_action_assignee_label = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    next_action_due_on = table.Column<DateOnly>(type: "date", nullable: true),
                    created_with_key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_support_request", x => x.id);
                    table.ForeignKey(
                        name: "fk_support_request_veteran_case_case_id",
                        column: x => x.case_id,
                        principalSchema: "veterans",
                        principalTable: "veteran_case",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_case_event_case_id_at_id",
                schema: "veterans",
                table: "case_event",
                columns: new[] { "case_id", "at", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_case_event_case_id_created_with_key",
                schema: "veterans",
                table: "case_event",
                columns: new[] { "case_id", "created_with_key" },
                unique: true,
                filter: "created_with_key is not null");

            migrationBuilder.CreateIndex(
                name: "ix_reminder_step_subject_key_kind_due_on",
                schema: "veterans",
                table: "reminder_step",
                columns: new[] { "subject_key", "kind", "due_on" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_support_request_case_id_created_with_key",
                schema: "veterans",
                table: "support_request",
                columns: new[] { "case_id", "created_with_key" },
                unique: true,
                filter: "created_with_key is not null");

            migrationBuilder.CreateIndex(
                name: "ix_support_request_case_id_status",
                schema: "veterans",
                table: "support_request",
                columns: new[] { "case_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_support_request_next_action_assignee_user_id",
                schema: "veterans",
                table: "support_request",
                column: "next_action_assignee_user_id",
                filter: "next_action_assignee_user_id is not null");

            migrationBuilder.CreateIndex(
                name: "ix_support_request_next_action_due_on",
                schema: "veterans",
                table: "support_request",
                column: "next_action_due_on",
                filter: "status in ('new','in_progress','waiting')");

            migrationBuilder.CreateIndex(
                name: "ix_support_request_number",
                schema: "veterans",
                table: "support_request",
                column: "number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_veteran_case_closed_on",
                schema: "veterans",
                table: "veteran_case",
                column: "closed_on");

            migrationBuilder.CreateIndex(
                name: "ix_veteran_case_code",
                schema: "veterans",
                table: "veteran_case",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_veteran_case_coordinator_user_id_stage",
                schema: "veterans",
                table: "veteran_case",
                columns: new[] { "coordinator_user_id", "stage" });

            migrationBuilder.CreateIndex(
                name: "ix_veteran_case_department_id_stage",
                schema: "veterans",
                table: "veteran_case",
                columns: new[] { "department_id", "stage" });

            migrationBuilder.CreateIndex(
                name: "ix_veteran_case_person_id",
                schema: "veterans",
                table: "veteran_case",
                column: "person_id",
                unique: true,
                filter: "stage <> 'closed'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "case_event",
                schema: "veterans");

            migrationBuilder.DropTable(
                name: "reminder_step",
                schema: "veterans");

            migrationBuilder.DropTable(
                name: "support_request",
                schema: "veterans");

            migrationBuilder.DropTable(
                name: "veteran_case",
                schema: "veterans");

            migrationBuilder.DropSequence(
                name: "case_code",
                schema: "veterans");

            migrationBuilder.DropSequence(
                name: "request_number",
                schema: "veterans");
        }
    }
}
