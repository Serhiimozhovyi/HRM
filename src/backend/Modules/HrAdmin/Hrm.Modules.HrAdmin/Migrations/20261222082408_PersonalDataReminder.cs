using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.HrAdmin.Migrations
{
    /// <inheritdoc />
    public partial class PersonalDataReminder : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "personal_data_reminder",
                schema: "hradmin",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    person_id = table.Column<Guid>(type: "uuid", nullable: false),
                    due_on = table.Column<DateOnly>(type: "date", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_personal_data_reminder", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_personal_data_reminder_due_on",
                schema: "hradmin",
                table: "personal_data_reminder",
                column: "due_on");

            migrationBuilder.CreateIndex(
                name: "ix_personal_data_reminder_person_id_due_on",
                schema: "hradmin",
                table: "personal_data_reminder",
                columns: new[] { "person_id", "due_on" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "personal_data_reminder",
                schema: "hradmin");
        }
    }
}
