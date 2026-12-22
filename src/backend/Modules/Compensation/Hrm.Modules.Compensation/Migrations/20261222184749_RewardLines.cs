using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Compensation.Migrations
{
    /// <inheritdoc />
    public partial class RewardLines : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "parts",
                schema: "comp",
                table: "reward_statement",
                type: "jsonb",
                nullable: false,
                defaultValueSql: "'[]'::jsonb");

            migrationBuilder.CreateTable(
                name: "reward_import",
                schema: "comp",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    source = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    dry_run = table.Column<bool>(type: "boolean", nullable: false),
                    applied = table.Column<bool>(type: "boolean", nullable: false),
                    years = table.Column<int[]>(type: "integer[]", nullable: false),
                    enterprise_ids = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    limited = table.Column<bool>(type: "boolean", nullable: false),
                    rows = table.Column<int>(type: "integer", nullable: false),
                    people = table.Column<int>(type: "integer", nullable: false),
                    replaced = table.Column<int>(type: "integer", nullable: false),
                    rejected = table.Column<int>(type: "integer", nullable: false),
                    errors = table.Column<string>(type: "jsonb", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_reward_import", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "reward_line",
                schema: "comp",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    year = table.Column<int>(type: "integer", nullable: false),
                    enterprise_id = table.Column<Guid>(type: "uuid", nullable: false),
                    person_id = table.Column<Guid>(type: "uuid", nullable: false),
                    article = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    import_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_reward_line", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_reward_import_started_at",
                schema: "comp",
                table: "reward_import",
                column: "started_at");

            migrationBuilder.CreateIndex(
                name: "ix_reward_line_person_id_year",
                schema: "comp",
                table: "reward_line",
                columns: new[] { "person_id", "year" });

            migrationBuilder.CreateIndex(
                name: "ix_reward_line_year_enterprise_id_person_id_article_name",
                schema: "comp",
                table: "reward_line",
                columns: new[] { "year", "enterprise_id", "person_id", "article", "name" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "reward_import",
                schema: "comp");

            migrationBuilder.DropTable(
                name: "reward_line",
                schema: "comp");

            migrationBuilder.DropColumn(
                name: "parts",
                schema: "comp",
                table: "reward_statement");
        }
    }
}
