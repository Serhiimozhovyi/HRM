using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Psychology.Migrations
{
    /// <inheritdoc />
    public partial class GroupFeedbackQueue : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "group_feedback_queue",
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
                    table.PrimaryKey("pk_group_feedback_queue", x => x.id);
                    table.CheckConstraint("ck_group_feedback_queue_score", "score between 1 and 5");
                    table.ForeignKey(
                        name: "fk_group_feedback_queue_group_event_event_id",
                        column: x => x.event_id,
                        principalSchema: "psych",
                        principalTable: "group_event",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_group_feedback_queue_event_id",
                schema: "psych",
                table: "group_feedback_queue",
                column: "event_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "group_feedback_queue",
                schema: "psych");
        }
    }
}
