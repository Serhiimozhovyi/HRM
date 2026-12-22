using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Recruiting.Migrations
{
    /// <inheritdoc />
    public partial class RequisitionContent : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "edited_by",
                schema: "recruit",
                table: "requisition",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "returned_at",
                schema: "recruit",
                table: "requisition",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "submit_count",
                schema: "recruit",
                table: "requisition",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "version",
                schema: "recruit",
                table: "requisition",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.CreateTable(
                name: "requisition_template",
                schema: "recruit",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    fields = table.Column<string>(type: "jsonb", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_requisition_template", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "requisition_version",
                schema: "recruit",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    requisition_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<int>(type: "integer", nullable: false),
                    headcount = table.Column<int>(type: "integer", nullable: false),
                    fields = table.Column<string>(type: "jsonb", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_requisition_version", x => x.id);
                    table.ForeignKey(
                        name: "fk_requisition_version_requisition_requisition_id",
                        column: x => x.requisition_id,
                        principalSchema: "recruit",
                        principalTable: "requisition",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_requisition_template_name",
                schema: "recruit",
                table: "requisition_template",
                column: "name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_requisition_version_requisition_id_number",
                schema: "recruit",
                table: "requisition_version",
                columns: new[] { "requisition_id", "number" },
                unique: true);

            // Наявні заявки: чинний зміст стає версією 1, подані вважаємо поданими один раз.
            migrationBuilder.Sql(@"alter table recruit.requisition alter column version drop default;");
            migrationBuilder.Sql(@"update recruit.requisition set submit_count = 1 where submitted_at is not null;");
            migrationBuilder.Sql(@"insert into recruit.requisition_version (id, requisition_id, number, headcount, fields, created_at, created_by)
select md5('recruit.requisition_version:' || id || ':1')::uuid, id, 1, headcount, fields, created_at, created_by from recruit.requisition
on conflict (requisition_id, number) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "requisition_template",
                schema: "recruit");

            migrationBuilder.DropTable(
                name: "requisition_version",
                schema: "recruit");

            migrationBuilder.DropColumn(
                name: "edited_by",
                schema: "recruit",
                table: "requisition");

            migrationBuilder.DropColumn(
                name: "returned_at",
                schema: "recruit",
                table: "requisition");

            migrationBuilder.DropColumn(
                name: "submit_count",
                schema: "recruit",
                table: "requisition");

            migrationBuilder.DropColumn(
                name: "version",
                schema: "recruit",
                table: "requisition");
        }
    }
}
