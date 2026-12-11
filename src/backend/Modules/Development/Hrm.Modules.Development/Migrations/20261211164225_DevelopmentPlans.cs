using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Development.Migrations
{
    /// <inheritdoc />
    public partial class DevelopmentPlans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "idp",
                schema: "develop",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    person_id = table.Column<Guid>(type: "uuid", nullable: false),
                    department_id = table.Column<Guid>(type: "uuid", nullable: false),
                    nomination_id = table.Column<Guid>(type: "uuid", nullable: true),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    period_from = table.Column<DateOnly>(type: "date", nullable: false),
                    period_to = table.Column<DateOnly>(type: "date", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    owner_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    activated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    content_changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    acknowledged_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    next_review_on = table.Column<DateOnly>(type: "date", nullable: true),
                    review_notified_for = table.Column<DateOnly>(type: "date", nullable: true),
                    update_notified_on = table.Column<DateOnly>(type: "date", nullable: true),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    closed_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    cancel_reason = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_idp", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "idp_goal",
                schema: "develop",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    idp_id = table.Column<Guid>(type: "uuid", nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false),
                    title = table.Column<string>(type: "text", nullable: false),
                    due_on = table.Column<DateOnly>(type: "date", nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_idp_goal", x => x.id);
                    table.ForeignKey(
                        name: "fk_idp_goal_idp_idp_id",
                        column: x => x.idp_id,
                        principalSchema: "develop",
                        principalTable: "idp",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "idp_review",
                schema: "develop",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    idp_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reviewed_on = table.Column<DateOnly>(type: "date", nullable: false),
                    closing = table.Column<bool>(type: "boolean", nullable: false),
                    comment = table.Column<string>(type: "text", nullable: false),
                    done_actions = table.Column<int>(type: "integer", nullable: false),
                    total_actions = table.Column<int>(type: "integer", nullable: false),
                    by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_idp_review", x => x.id);
                    table.ForeignKey(
                        name: "fk_idp_review_idp_idp_id",
                        column: x => x.idp_id,
                        principalSchema: "develop",
                        principalTable: "idp",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "idp_action",
                schema: "develop",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    idp_id = table.Column<Guid>(type: "uuid", nullable: false),
                    goal_id = table.Column<Guid>(type: "uuid", nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    title = table.Column<string>(type: "text", nullable: false),
                    course_id = table.Column<Guid>(type: "uuid", nullable: true),
                    program_id = table.Column<Guid>(type: "uuid", nullable: true),
                    assignment_id = table.Column<Guid>(type: "uuid", nullable: true),
                    program_enrolment_id = table.Column<Guid>(type: "uuid", nullable: true),
                    due_on = table.Column<DateOnly>(type: "date", nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    done_on = table.Column<DateOnly>(type: "date", nullable: true),
                    done_by = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    done_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_idp_action", x => x.id);
                    table.ForeignKey(
                        name: "fk_idp_action_course_course_id",
                        column: x => x.course_id,
                        principalSchema: "develop",
                        principalTable: "course",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_idp_action_idp_goal_goal_id",
                        column: x => x.goal_id,
                        principalSchema: "develop",
                        principalTable: "idp_goal",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_idp_action_idp_idp_id",
                        column: x => x.idp_id,
                        principalSchema: "develop",
                        principalTable: "idp",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_idp_action_program_program_id",
                        column: x => x.program_id,
                        principalSchema: "develop",
                        principalTable: "program",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_idp_department_id_status",
                schema: "develop",
                table: "idp",
                columns: new[] { "department_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_idp_owner_user_id_status",
                schema: "develop",
                table: "idp",
                columns: new[] { "owner_user_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_idp_person_id",
                schema: "develop",
                table: "idp",
                column: "person_id",
                unique: true,
                filter: "status in ('draft','active')");

            migrationBuilder.CreateIndex(
                name: "ix_idp_status_next_review_on",
                schema: "develop",
                table: "idp",
                columns: new[] { "status", "next_review_on" });

            migrationBuilder.CreateIndex(
                name: "ix_idp_action_assignment_id",
                schema: "develop",
                table: "idp_action",
                column: "assignment_id");

            migrationBuilder.CreateIndex(
                name: "ix_idp_action_course_id",
                schema: "develop",
                table: "idp_action",
                column: "course_id");

            migrationBuilder.CreateIndex(
                name: "ix_idp_action_goal_id",
                schema: "develop",
                table: "idp_action",
                column: "goal_id");

            migrationBuilder.CreateIndex(
                name: "ix_idp_action_idp_id",
                schema: "develop",
                table: "idp_action",
                column: "idp_id");

            migrationBuilder.CreateIndex(
                name: "ix_idp_action_program_enrolment_id",
                schema: "develop",
                table: "idp_action",
                column: "program_enrolment_id");

            migrationBuilder.CreateIndex(
                name: "ix_idp_action_program_id",
                schema: "develop",
                table: "idp_action",
                column: "program_id");

            migrationBuilder.CreateIndex(
                name: "ix_idp_goal_idp_id",
                schema: "develop",
                table: "idp_goal",
                column: "idp_id");

            migrationBuilder.CreateIndex(
                name: "ix_idp_review_idp_id",
                schema: "develop",
                table: "idp_review",
                column: "idp_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "idp_action",
                schema: "develop");

            migrationBuilder.DropTable(
                name: "idp_review",
                schema: "develop");

            migrationBuilder.DropTable(
                name: "idp_goal",
                schema: "develop");

            migrationBuilder.DropTable(
                name: "idp",
                schema: "develop");
        }
    }
}
