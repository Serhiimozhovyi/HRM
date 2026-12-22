using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Recruiting.Migrations
{
    /// <inheritdoc />
    public partial class OfferApproval : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "decided_at",
                schema: "recruit",
                table: "offer",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "submitted_at",
                schema: "recruit",
                table: "offer",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "submitted_by",
                schema: "recruit",
                table: "offer",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "offer_approval_step",
                schema: "recruit",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    offer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    process_run_id = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_by = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_offer_approval_step", x => x.id);
                    table.ForeignKey(
                        name: "fk_offer_approval_step_offer_offer_id",
                        column: x => x.offer_id,
                        principalSchema: "recruit",
                        principalTable: "offer",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "offer_department_rule",
                schema: "recruit",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    department_id = table.Column<Guid>(type: "uuid", nullable: false),
                    hrbp_approval = table.Column<bool>(type: "boolean", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_offer_department_rule", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_offer_approval_step_offer_id_kind",
                schema: "recruit",
                table: "offer_approval_step",
                columns: new[] { "offer_id", "kind" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_offer_approval_step_pending",
                schema: "recruit",
                table: "offer_approval_step",
                column: "kind",
                filter: "status = 'pending'");

            migrationBuilder.CreateIndex(
                name: "ix_offer_department_rule_department_id",
                schema: "recruit",
                table: "offer_department_rule",
                column: "department_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "offer_approval_step",
                schema: "recruit");

            migrationBuilder.DropTable(
                name: "offer_department_rule",
                schema: "recruit");

            migrationBuilder.DropColumn(
                name: "decided_at",
                schema: "recruit",
                table: "offer");

            migrationBuilder.DropColumn(
                name: "submitted_at",
                schema: "recruit",
                table: "offer");

            migrationBuilder.DropColumn(
                name: "submitted_by",
                schema: "recruit",
                table: "offer");
        }
    }
}
