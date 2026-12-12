using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Psychology.Migrations
{
    /// <inheritdoc />
    public partial class GroupEvents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "group_event",
                schema: "psych",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    description = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    goal = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    host_staff_id = table.Column<Guid>(type: "uuid", nullable: true),
                    host_external = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    starts_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    format = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    location = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    meeting_link_protected = table.Column<string>(type: "text", nullable: true),
                    capacity = table.Column<int>(type: "integer", nullable: true),
                    audience_enterprise_ids = table.Column<List<Guid>>(type: "uuid[]", nullable: false),
                    self_registration = table.Column<bool>(type: "boolean", nullable: false),
                    registration_closes_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    held_count = table.Column<int>(type: "integer", nullable: true),
                    summary_protected = table.Column<string>(type: "text", nullable: true),
                    cancelled_reason_protected = table.Column<string>(type: "text", nullable: true),
                    cancelled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    taken = table.Column<int>(type: "integer", nullable: false),
                    waitlist_next = table.Column<int>(type: "integer", nullable: false),
                    feedback_count = table.Column<int>(type: "integer", nullable: false),
                    feedback_avg = table.Column<decimal>(type: "numeric(3,2)", precision: 3, scale: 2, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_group_event", x => x.id);
                    table.ForeignKey(
                        name: "fk_group_event_staff_host_staff_id",
                        column: x => x.host_staff_id,
                        principalSchema: "psych",
                        principalTable: "staff",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "group_participant",
                schema: "psych",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    waitlist_seq = table.Column<int>(type: "integer", nullable: true),
                    offer_expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    reminded_day_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    reminded2h_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    consent_version = table.Column<int>(type: "integer", nullable: false),
                    consent_source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_group_participant", x => x.id);
                    table.ForeignKey(
                        name: "fk_group_participant_client_client_id",
                        column: x => x.client_id,
                        principalSchema: "psych",
                        principalTable: "client",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_group_participant_group_event_event_id",
                        column: x => x.event_id,
                        principalSchema: "psych",
                        principalTable: "group_event",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_group_event_host_staff_id",
                schema: "psych",
                table: "group_event",
                column: "host_staff_id");

            migrationBuilder.CreateIndex(
                name: "ix_group_event_starts_at",
                schema: "psych",
                table: "group_event",
                column: "starts_at");

            migrationBuilder.CreateIndex(
                name: "ix_group_event_status_starts_at",
                schema: "psych",
                table: "group_event",
                columns: new[] { "status", "starts_at" });

            migrationBuilder.CreateIndex(
                name: "ix_group_participant_client_id",
                schema: "psych",
                table: "group_participant",
                column: "client_id");

            migrationBuilder.CreateIndex(
                name: "ux_group_participant_event_client",
                schema: "psych",
                table: "group_participant",
                columns: new[] { "event_id", "client_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "group_participant",
                schema: "psych");

            migrationBuilder.DropTable(
                name: "group_event",
                schema: "psych");
        }
    }
}
