using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Recruiting.Migrations
{
    /// <summary>
    /// Назва особистого виду унікальна без урахування регістру: «Мої» і «мої» — той самий вид. Індекс за виразом
    /// <c>lower(name)</c> EF не моделює, тож він створюється сирим SQL; порушення обробники перекладають у 409 <c>view_name_exists</c>.
    /// </summary>
    public partial class SavedViewNameIgnoreCase : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_saved_view_owner_list_name",
                schema: "recruit",
                table: "saved_view");

            migrationBuilder.Sql(
                "create unique index ux_saved_view_owner_list_lower_name on recruit.saved_view (owner_user_id, list_key, lower(name));");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("drop index if exists recruit.ux_saved_view_owner_list_lower_name;");

            migrationBuilder.CreateIndex(
                name: "ux_saved_view_owner_list_name",
                schema: "recruit",
                table: "saved_view",
                columns: new[] { "owner_user_id", "list_key", "name" },
                unique: true);
        }
    }
}
