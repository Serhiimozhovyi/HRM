using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Veterans.Migrations
{
    /// <inheritdoc />
    public partial class MilitarySuggestions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "feed_state",
                schema: "veterans",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    key = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    cursor = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_feed_state", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "military_suggestion",
                schema: "veterans",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    feed_change_id = table.Column<Guid>(type: "uuid", nullable: false),
                    person_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    change = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    changed_on = table.Column<DateOnly>(type: "date", nullable: false),
                    department_id = table.Column<Guid>(type: "uuid", nullable: true),
                    case_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    dismiss_reason = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    handled_by = table.Column<Guid>(type: "uuid", nullable: true),
                    handled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_military_suggestion", x => x.id);
                    table.ForeignKey(
                        name: "fk_military_suggestion_veteran_case_case_id",
                        column: x => x.case_id,
                        principalSchema: "veterans",
                        principalTable: "veteran_case",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_feed_state_key",
                schema: "veterans",
                table: "feed_state",
                column: "key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_military_suggestion_case_id",
                schema: "veterans",
                table: "military_suggestion",
                column: "case_id");

            migrationBuilder.CreateIndex(
                name: "ix_military_suggestion_feed_change_id",
                schema: "veterans",
                table: "military_suggestion",
                column: "feed_change_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_military_suggestion_handled_at",
                schema: "veterans",
                table: "military_suggestion",
                column: "handled_at",
                filter: "status <> 'open'");

            migrationBuilder.CreateIndex(
                name: "ix_military_suggestion_person_id_status",
                schema: "veterans",
                table: "military_suggestion",
                columns: new[] { "person_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_military_suggestion_status_department_id",
                schema: "veterans",
                table: "military_suggestion",
                columns: new[] { "status", "department_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "feed_state",
                schema: "veterans");

            migrationBuilder.DropTable(
                name: "military_suggestion",
                schema: "veterans");
        }
    }
}
