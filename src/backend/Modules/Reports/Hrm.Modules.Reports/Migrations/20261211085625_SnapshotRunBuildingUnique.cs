using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Reports.Migrations
{
    /// <inheritdoc />
    public partial class SnapshotRunBuildingUnique : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Кілька рядків building (до індексу) — лишається найновіший, решта закривається як failed.
            migrationBuilder.Sql("""
                update reports.snapshot_run set status = 'failed', error_code = 'superseded', finished_at = now()
                where status = 'building'
                  and id <> (select id from reports.snapshot_run where status = 'building' order by started_at desc, id desc limit 1);
                """);

            migrationBuilder.CreateIndex(
                name: "ux_snapshot_run_building",
                schema: "reports",
                table: "snapshot_run",
                column: "status",
                unique: true,
                filter: "status = 'building'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_snapshot_run_building",
                schema: "reports",
                table: "snapshot_run");
        }
    }
}
