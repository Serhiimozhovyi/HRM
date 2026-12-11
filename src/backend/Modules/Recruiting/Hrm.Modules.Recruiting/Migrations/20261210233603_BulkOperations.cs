using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Recruiting.Migrations
{
    /// <inheritdoc />
    public partial class BulkOperations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "bulk_operation_id",
                schema: "recruit",
                table: "stage_transition",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "reserve_since",
                schema: "recruit",
                table: "candidate",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "bulk_operation_id",
                schema: "recruit",
                table: "application",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "bulk_operation",
                schema: "recruit",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    action = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    selection_kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    filter = table.Column<string>(type: "jsonb", nullable: false),
                    has_query = table.Column<bool>(type: "boolean", nullable: false),
                    @params = table.Column<string>(name: "params", type: "jsonb", nullable: false),
                    total = table.Column<int>(type: "integer", nullable: false),
                    succeeded = table.Column<int>(type: "integer", nullable: false),
                    failed = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bulk_operation", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "reserve_entry",
                schema: "recruit",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    candidate_id = table.Column<Guid>(type: "uuid", nullable: false),
                    action = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    mode = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: true),
                    closed_applications = table.Column<int>(type: "integer", nullable: false),
                    bulk_operation_id = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_reserve_entry", x => x.id);
                    table.ForeignKey(
                        name: "fk_reserve_entry_bulk_operation_bulk_operation_id",
                        column: x => x.bulk_operation_id,
                        principalSchema: "recruit",
                        principalTable: "bulk_operation",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_reserve_entry_candidate_candidate_id",
                        column: x => x.candidate_id,
                        principalSchema: "recruit",
                        principalTable: "candidate",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_stage_transition_bulk_operation",
                schema: "recruit",
                table: "stage_transition",
                column: "bulk_operation_id",
                filter: "bulk_operation_id is not null");

            migrationBuilder.CreateIndex(
                name: "ix_candidate_reserve",
                schema: "recruit",
                table: "candidate",
                column: "reserve_since",
                filter: "reserve_since is not null");

            migrationBuilder.CreateIndex(
                name: "ix_application_bulk_operation",
                schema: "recruit",
                table: "application",
                column: "bulk_operation_id",
                filter: "bulk_operation_id is not null");

            migrationBuilder.CreateIndex(
                name: "ix_bulk_operation_by_user_id_created_at",
                schema: "recruit",
                table: "bulk_operation",
                columns: new[] { "by_user_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_reserve_entry_bulk_operation_id",
                schema: "recruit",
                table: "reserve_entry",
                column: "bulk_operation_id");

            migrationBuilder.CreateIndex(
                name: "ix_reserve_entry_candidate_id_created_at",
                schema: "recruit",
                table: "reserve_entry",
                columns: new[] { "candidate_id", "created_at" });

            migrationBuilder.AddForeignKey(
                name: "fk_application_bulk_operations_bulk_operation_id",
                schema: "recruit",
                table: "application",
                column: "bulk_operation_id",
                principalSchema: "recruit",
                principalTable: "bulk_operation",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_stage_transition_bulk_operations_bulk_operation_id",
                schema: "recruit",
                table: "stage_transition",
                column: "bulk_operation_id",
                principalSchema: "recruit",
                principalTable: "bulk_operation",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_application_bulk_operations_bulk_operation_id",
                schema: "recruit",
                table: "application");

            migrationBuilder.DropForeignKey(
                name: "fk_stage_transition_bulk_operations_bulk_operation_id",
                schema: "recruit",
                table: "stage_transition");

            migrationBuilder.DropTable(
                name: "reserve_entry",
                schema: "recruit");

            migrationBuilder.DropTable(
                name: "bulk_operation",
                schema: "recruit");

            migrationBuilder.DropIndex(
                name: "ix_stage_transition_bulk_operation",
                schema: "recruit",
                table: "stage_transition");

            migrationBuilder.DropIndex(
                name: "ix_candidate_reserve",
                schema: "recruit",
                table: "candidate");

            migrationBuilder.DropIndex(
                name: "ix_application_bulk_operation",
                schema: "recruit",
                table: "application");

            migrationBuilder.DropColumn(
                name: "bulk_operation_id",
                schema: "recruit",
                table: "stage_transition");

            migrationBuilder.DropColumn(
                name: "reserve_since",
                schema: "recruit",
                table: "candidate");

            migrationBuilder.DropColumn(
                name: "bulk_operation_id",
                schema: "recruit",
                table: "application");
        }
    }
}
