using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Psychology.Migrations
{
    /// <inheritdoc />
    public partial class GroupSessions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateSequence(
                name: "group_session_code",
                schema: "psych");

            migrationBuilder.CreateSequence(
                name: "group_waitlist_seq",
                schema: "psych");

            migrationBuilder.AddColumn<bool>(
                name: "group_only",
                schema: "psych",
                table: "client",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "group_session",
                schema: "psych",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<long>(type: "bigint", nullable: false, defaultValueSql: "nextval('psych.group_session_code')"),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    description = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    goal = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    staff_id = table.Column<Guid>(type: "uuid", nullable: false),
                    host_staff_id = table.Column<Guid>(type: "uuid", nullable: true),
                    host_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    starts_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    format = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    location = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    meeting_link_protected = table.Column<string>(type: "text", nullable: true),
                    capacity = table.Column<int>(type: "integer", nullable: false),
                    seats_taken = table.Column<int>(type: "integer", nullable: false),
                    waitlisted = table.Column<int>(type: "integer", nullable: false),
                    waitlist_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    audience_enterprise_ids = table.Column<List<Guid>>(type: "uuid[]", nullable: false),
                    invite_only = table.Column<bool>(type: "boolean", nullable: false),
                    enterprise_id = table.Column<Guid>(type: "uuid", nullable: true),
                    feedback_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    published_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cancelled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    held_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    extra_participants = table.Column<int>(type: "integer", nullable: false),
                    summary_protected = table.Column<string>(type: "text", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_group_session", x => x.id);
                    table.CheckConstraint("ck_group_session_seats_taken", "seats_taken >= 0");
                    table.CheckConstraint("ck_group_session_waitlisted", "waitlisted >= 0");
                    table.ForeignKey(
                        name: "fk_group_session_staff_host_staff_id",
                        column: x => x.host_staff_id,
                        principalSchema: "psych",
                        principalTable: "staff",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_group_session_staff_staff_id",
                        column: x => x.staff_id,
                        principalSchema: "psych",
                        principalTable: "staff",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "group_registration",
                schema: "psych",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    session_id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    waitlist_seq = table.Column<long>(type: "bigint", nullable: true),
                    source = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    promoted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cancelled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    reminded_day_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    reminded2h_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_group_registration", x => x.id);
                    table.ForeignKey(
                        name: "fk_group_registration_client_client_id",
                        column: x => x.client_id,
                        principalSchema: "psych",
                        principalTable: "client",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_group_registration_group_session_session_id",
                        column: x => x.session_id,
                        principalSchema: "psych",
                        principalTable: "group_session",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_group_registration_client_id",
                schema: "psych",
                table: "group_registration",
                column: "client_id");

            migrationBuilder.CreateIndex(
                name: "ix_group_registration_session_id_status_waitlist_seq",
                schema: "psych",
                table: "group_registration",
                columns: new[] { "session_id", "status", "waitlist_seq" });

            migrationBuilder.CreateIndex(
                name: "ux_group_registration_active",
                schema: "psych",
                table: "group_registration",
                columns: new[] { "session_id", "client_id" },
                unique: true,
                filter: "status in ('registered', 'waitlisted')");

            migrationBuilder.CreateIndex(
                name: "ix_group_session_host_staff_id",
                schema: "psych",
                table: "group_session",
                column: "host_staff_id");

            migrationBuilder.CreateIndex(
                name: "ix_group_session_staff_id_starts_at",
                schema: "psych",
                table: "group_session",
                columns: new[] { "staff_id", "starts_at" });

            migrationBuilder.CreateIndex(
                name: "ix_group_session_starts_at",
                schema: "psych",
                table: "group_session",
                column: "starts_at");

            migrationBuilder.CreateIndex(
                name: "ix_group_session_status_starts_at",
                schema: "psych",
                table: "group_session",
                columns: new[] { "status", "starts_at" });

            migrationBuilder.CreateIndex(
                name: "ux_group_session_code",
                schema: "psych",
                table: "group_session",
                column: "code",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "group_registration",
                schema: "psych");

            migrationBuilder.DropTable(
                name: "group_session",
                schema: "psych");

            migrationBuilder.DropColumn(
                name: "group_only",
                schema: "psych",
                table: "client");

            migrationBuilder.DropSequence(
                name: "group_session_code",
                schema: "psych");

            migrationBuilder.DropSequence(
                name: "group_waitlist_seq",
                schema: "psych");
        }
    }
}
