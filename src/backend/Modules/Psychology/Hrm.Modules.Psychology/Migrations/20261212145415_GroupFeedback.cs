using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Psychology.Migrations
{
    /// <inheritdoc />
    public partial class GroupFeedback : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "feedback_closed_at",
                schema: "psych",
                table: "group_event",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "feedback_closes_at",
                schema: "psych",
                table: "group_event",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "group_feedback",
                schema: "psych",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    score = table.Column<int>(type: "integer", nullable: false),
                    comment_protected = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_group_feedback", x => x.id);
                    table.CheckConstraint("ck_group_feedback_score", "score between 1 and 5");
                    table.ForeignKey(
                        name: "fk_group_feedback_group_event_event_id",
                        column: x => x.event_id,
                        principalSchema: "psych",
                        principalTable: "group_event",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "group_feedback_buffer",
                schema: "psych",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    score = table.Column<int>(type: "integer", nullable: false),
                    comment_protected = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_group_feedback_buffer", x => x.id);
                    table.CheckConstraint("ck_group_feedback_buffer_score", "score between 1 and 5");
                    table.ForeignKey(
                        name: "fk_group_feedback_buffer_group_event_event_id",
                        column: x => x.event_id,
                        principalSchema: "psych",
                        principalTable: "group_event",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "group_feedback_token",
                schema: "psych",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_group_feedback_token", x => x.id);
                    table.ForeignKey(
                        name: "fk_group_feedback_token_group_event_event_id",
                        column: x => x.event_id,
                        principalSchema: "psych",
                        principalTable: "group_event",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_group_feedback_event_id",
                schema: "psych",
                table: "group_feedback",
                column: "event_id");

            migrationBuilder.CreateIndex(
                name: "ix_group_feedback_buffer_event_id",
                schema: "psych",
                table: "group_feedback_buffer",
                column: "event_id");

            migrationBuilder.CreateIndex(
                name: "ux_group_feedback_token_event_hash",
                schema: "psych",
                table: "group_feedback_token",
                columns: new[] { "event_id", "client_hash" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "group_feedback",
                schema: "psych");

            migrationBuilder.DropTable(
                name: "group_feedback_buffer",
                schema: "psych");

            migrationBuilder.DropTable(
                name: "group_feedback_token",
                schema: "psych");

            migrationBuilder.DropColumn(
                name: "feedback_closed_at",
                schema: "psych",
                table: "group_event");

            migrationBuilder.DropColumn(
                name: "feedback_closes_at",
                schema: "psych",
                table: "group_event");
        }
    }
}
