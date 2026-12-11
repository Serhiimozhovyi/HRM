using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Psychology.Migrations
{
    /// <inheritdoc />
    public partial class ClientCode : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateSequence(
                name: "client_code",
                schema: "psych");

            migrationBuilder.AddColumn<long>(
                name: "code",
                schema: "psych",
                table: "client",
                type: "bigint",
                nullable: false,
                defaultValueSql: "nextval('psych.client_code')");

            // Наявні клієнти нумеруються за порядком створення; послідовність продовжує з найбільшого коду.
            migrationBuilder.Sql("""
                with ordered as (select id, row_number() over (order by created_at, id) as rn from psych.client)
                update psych.client c set code = ordered.rn from ordered where c.id = ordered.id;
                select setval('psych.client_code', greatest((select coalesce(max(code), 0) from psych.client), 1),
                              exists (select 1 from psych.client));
                """);

            migrationBuilder.CreateIndex(
                name: "ux_client_code",
                schema: "psych",
                table: "client",
                column: "code",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_client_code",
                schema: "psych",
                table: "client");

            migrationBuilder.DropColumn(
                name: "code",
                schema: "psych",
                table: "client");

            migrationBuilder.DropSequence(
                name: "client_code",
                schema: "psych");
        }
    }
}
