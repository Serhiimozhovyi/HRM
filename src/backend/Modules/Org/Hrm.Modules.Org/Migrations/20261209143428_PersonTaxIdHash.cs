using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Org.Migrations
{
    /// <inheritdoc />
    public partial class PersonTaxIdHash : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "tax_id_hash",
                schema: "org",
                table: "person",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ux_person_tax_id_hash",
                schema: "org",
                table: "person",
                column: "tax_id_hash",
                unique: true,
                filter: "tax_id_hash is not null");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_person_tax_id_hash",
                schema: "org",
                table: "person");

            migrationBuilder.DropColumn(
                name: "tax_id_hash",
                schema: "org",
                table: "person");
        }
    }
}
