using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Psychology.Migrations
{
    /// <inheritdoc />
    public partial class GroupFeedbackPendingTokens : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "group_feedback_flush_state",
                schema: "psych",
                columns: table => new
                {
                    event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_group_feedback_flush_state", x => x.event_id);
                    table.ForeignKey(
                        name: "fk_group_feedback_flush_state_group_event_event_id",
                        column: x => x.event_id,
                        principalSchema: "psych",
                        principalTable: "group_event",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "group_feedback_token_pending",
                schema: "psych",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_group_feedback_token_pending", x => x.id);
                    table.ForeignKey(
                        name: "fk_group_feedback_token_pending_group_event_event_id",
                        column: x => x.event_id,
                        principalSchema: "psych",
                        principalTable: "group_event",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ux_group_feedback_token_pending_event_hash",
                schema: "psych",
                table: "group_feedback_token_pending",
                columns: new[] { "event_id", "client_hash" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "group_feedback_flush_state",
                schema: "psych");

            migrationBuilder.DropTable(
                name: "group_feedback_token_pending",
                schema: "psych");
        }
    }
}
