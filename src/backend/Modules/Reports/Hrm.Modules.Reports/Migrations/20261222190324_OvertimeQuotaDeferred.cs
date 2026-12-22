using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Reports.Migrations
{
    /// <inheritdoc />
    public partial class OvertimeQuotaDeferred : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "deferred",
                schema: "reports",
                table: "military_month",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "overtime_hours",
                schema: "reports",
                table: "employment_month",
                type: "numeric(6,2)",
                precision: 6,
                scale: 2,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "military_quota",
                schema: "reports",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    enterprise_id = table.Column<Guid>(type: "uuid", nullable: false),
                    percent = table.Column<int>(type: "integer", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_military_quota", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_military_quota_enterprise_id",
                schema: "reports",
                table: "military_quota",
                column: "enterprise_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "military_quota",
                schema: "reports");

            migrationBuilder.DropColumn(
                name: "deferred",
                schema: "reports",
                table: "military_month");

            migrationBuilder.DropColumn(
                name: "overtime_hours",
                schema: "reports",
                table: "employment_month");
        }
    }
}
