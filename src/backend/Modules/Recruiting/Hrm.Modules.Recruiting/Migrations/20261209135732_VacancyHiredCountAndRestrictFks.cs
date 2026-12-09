using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Recruiting.Migrations
{
    /// <inheritdoc />
    public partial class VacancyHiredCountAndRestrictFks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_application_candidate_candidate_id",
                schema: "recruit",
                table: "application");

            migrationBuilder.DropForeignKey(
                name: "fk_application_vacancy_vacancy_id",
                schema: "recruit",
                table: "application");

            migrationBuilder.DropForeignKey(
                name: "fk_candidate_file_candidate_candidate_id",
                schema: "recruit",
                table: "candidate_file");

            migrationBuilder.AddColumn<int>(
                name: "hired_count",
                schema: "recruit",
                table: "vacancy",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            // Лічильник найнятих для наявних вакансій.
            migrationBuilder.Sql(@"update recruit.vacancy v set hired_count = (
  select count(*)::int from recruit.application a where a.vacancy_id = v.id and a.status = 'Hired');");

            // pg_trgm має жити в схемі public (шлях пошуку міграцій може бути іншим). Down розширення не чіпає: воно спільне.
            // Для CREATE EXTENSION ролі міграцій потрібне право CREATE на базу (src/backend/CLAUDE.md).
            migrationBuilder.Sql(@"create extension if not exists pg_trgm with schema public;
do $$ begin
  if (select n.nspname from pg_extension e join pg_namespace n on n.oid = e.extnamespace where e.extname = 'pg_trgm') <> 'public' then
    alter extension pg_trgm set schema public;
  end if;
end $$;");

            migrationBuilder.AddForeignKey(
                name: "fk_application_candidate_candidate_id",
                schema: "recruit",
                table: "application",
                column: "candidate_id",
                principalSchema: "recruit",
                principalTable: "candidate",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_application_vacancy_vacancy_id",
                schema: "recruit",
                table: "application",
                column: "vacancy_id",
                principalSchema: "recruit",
                principalTable: "vacancy",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_candidate_file_candidate_candidate_id",
                schema: "recruit",
                table: "candidate_file",
                column: "candidate_id",
                principalSchema: "recruit",
                principalTable: "candidate",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_application_candidate_candidate_id",
                schema: "recruit",
                table: "application");

            migrationBuilder.DropForeignKey(
                name: "fk_application_vacancy_vacancy_id",
                schema: "recruit",
                table: "application");

            migrationBuilder.DropForeignKey(
                name: "fk_candidate_file_candidate_candidate_id",
                schema: "recruit",
                table: "candidate_file");

            migrationBuilder.DropColumn(
                name: "hired_count",
                schema: "recruit",
                table: "vacancy");

            migrationBuilder.AddForeignKey(
                name: "fk_application_candidate_candidate_id",
                schema: "recruit",
                table: "application",
                column: "candidate_id",
                principalSchema: "recruit",
                principalTable: "candidate",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "fk_application_vacancy_vacancy_id",
                schema: "recruit",
                table: "application",
                column: "vacancy_id",
                principalSchema: "recruit",
                principalTable: "vacancy",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "fk_candidate_file_candidate_candidate_id",
                schema: "recruit",
                table: "candidate_file",
                column: "candidate_id",
                principalSchema: "recruit",
                principalTable: "candidate",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
