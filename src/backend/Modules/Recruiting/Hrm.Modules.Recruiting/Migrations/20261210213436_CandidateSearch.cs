using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Recruiting.Migrations
{
    /// <inheritdoc />
    public partial class CandidateSearch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateSequence(
                name: "application_number",
                schema: "recruit");

            migrationBuilder.CreateSequence(
                name: "candidate_number",
                schema: "recruit");

            migrationBuilder.AddColumn<long>(
                name: "number",
                schema: "recruit",
                table: "candidate",
                type: "bigint",
                nullable: false,
                defaultValueSql: "nextval('recruit.candidate_number')");

            migrationBuilder.AddColumn<long>(
                name: "number",
                schema: "recruit",
                table: "application",
                type: "bigint",
                nullable: false,
                defaultValueSql: "nextval('recruit.application_number')");

            // Наявні рядки нумеруються за порядком створення (created_at, id); послідовності продовжують з найбільшого номера.
            migrationBuilder.Sql("""
                with ordered as (select id, row_number() over (order by created_at, id) as rn from recruit.candidate)
                update recruit.candidate c set number = ordered.rn from ordered where c.id = ordered.id;
                select setval('recruit.candidate_number', greatest((select coalesce(max(number), 0) from recruit.candidate), 1),
                              exists (select 1 from recruit.candidate));
                with ordered as (select id, row_number() over (order by created_at, id) as rn from recruit.application)
                update recruit.application a set number = ordered.rn from ordered where a.id = ordered.id;
                select setval('recruit.application_number', greatest((select coalesce(max(number), 0) from recruit.application), 1),
                              exists (select 1 from recruit.application));
                """);

            migrationBuilder.CreateTable(
                name: "saved_view",
                schema: "recruit",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    list_key = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    filter = table.Column<string>(type: "jsonb", nullable: false),
                    sort = table.Column<string>(type: "jsonb", nullable: false),
                    columns = table.Column<string>(type: "jsonb", nullable: false),
                    is_default = table.Column<bool>(type: "boolean", nullable: false),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_saved_view", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_candidate_identity_contact_trgm",
                schema: "recruit",
                table: "candidate_identity",
                column: "value",
                filter: "kind in ('email', 'phone')")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });

            migrationBuilder.CreateIndex(
                name: "ix_candidate_live_id",
                schema: "recruit",
                table: "candidate",
                column: "id",
                descending: new bool[0],
                filter: "merged_into_id is null");

            migrationBuilder.CreateIndex(
                name: "ix_candidate_live_number",
                schema: "recruit",
                table: "candidate",
                column: "number",
                filter: "merged_into_id is null");

            migrationBuilder.CreateIndex(
                name: "ux_candidate_number",
                schema: "recruit",
                table: "candidate",
                column: "number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_application_candidate_active",
                schema: "recruit",
                table: "application",
                columns: new[] { "candidate_id", "sla_due_at" },
                filter: "status = 'Active'");

            migrationBuilder.CreateIndex(
                name: "ix_application_department_candidate",
                schema: "recruit",
                table: "application",
                columns: new[] { "department_id", "candidate_id" });

            migrationBuilder.CreateIndex(
                name: "ix_application_recruiter",
                schema: "recruit",
                table: "application",
                column: "recruiter_id",
                filter: "status = 'Active'");

            migrationBuilder.CreateIndex(
                name: "ux_application_number",
                schema: "recruit",
                table: "application",
                column: "number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_saved_view_default",
                schema: "recruit",
                table: "saved_view",
                columns: new[] { "owner_user_id", "list_key" },
                unique: true,
                filter: "is_default");

            migrationBuilder.CreateIndex(
                name: "ux_saved_view_owner_list_name",
                schema: "recruit",
                table: "saved_view",
                columns: new[] { "owner_user_id", "list_key", "name" },
                unique: true);

            // Індекс сортування за ПІБ з колацією uk-UA (є, і, ї на своїх місцях). Офіційні образи PostgreSQL і Azure Flexible Server
            // мають ICU-колацію uk-UA-x-icu; якщо її немає в кластері, створюємо її в public під тим самим іменем (запити
            // посилаються на «uk-UA-x-icu» без схеми). Ідемпотентно.
            migrationBuilder.Sql("""
                do $$
                begin
                  if not exists (select 1 from pg_collation where collname = 'uk-UA-x-icu') then
                    create collation public."uk-UA-x-icu" (provider = icu, locale = 'uk-UA');
                  end if;
                end $$;
                """);
            migrationBuilder.Sql("""
                create index if not exists ix_candidate_live_name
                    on recruit.candidate (full_name collate "uk-UA-x-icu", id) where merged_into_id is null;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("drop index if exists recruit.ix_candidate_live_name;");

            migrationBuilder.DropTable(
                name: "saved_view",
                schema: "recruit");

            migrationBuilder.DropIndex(
                name: "ix_candidate_identity_contact_trgm",
                schema: "recruit",
                table: "candidate_identity");

            migrationBuilder.DropIndex(
                name: "ix_candidate_live_id",
                schema: "recruit",
                table: "candidate");

            migrationBuilder.DropIndex(
                name: "ix_candidate_live_number",
                schema: "recruit",
                table: "candidate");

            migrationBuilder.DropIndex(
                name: "ux_candidate_number",
                schema: "recruit",
                table: "candidate");

            migrationBuilder.DropIndex(
                name: "ix_application_candidate_active",
                schema: "recruit",
                table: "application");

            migrationBuilder.DropIndex(
                name: "ix_application_department_candidate",
                schema: "recruit",
                table: "application");

            migrationBuilder.DropIndex(
                name: "ix_application_recruiter",
                schema: "recruit",
                table: "application");

            migrationBuilder.DropIndex(
                name: "ux_application_number",
                schema: "recruit",
                table: "application");

            migrationBuilder.DropColumn(
                name: "number",
                schema: "recruit",
                table: "candidate");

            migrationBuilder.DropColumn(
                name: "number",
                schema: "recruit",
                table: "application");

            migrationBuilder.DropSequence(
                name: "application_number",
                schema: "recruit");

            migrationBuilder.DropSequence(
                name: "candidate_number",
                schema: "recruit");
        }
    }
}
