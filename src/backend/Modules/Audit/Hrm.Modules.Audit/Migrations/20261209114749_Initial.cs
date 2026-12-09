using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Audit.Migrations
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "audit");

            migrationBuilder.CreateTable(
                name: "change_log",
                schema: "audit",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    module = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    entity_type = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    action = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    changes = table.Column<string>(type: "jsonb", nullable: false),
                    user_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    correlation_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_change_log", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_change_log_entity_type_entity_id_occurred_at",
                schema: "audit",
                table: "change_log",
                columns: new[] { "entity_type", "entity_id", "occurred_at" });

            migrationBuilder.Sql(@"-- Журнал лише на вставку (RFC §7). Три рівні захисту:
-- 1) REVOKE для PUBLIC і для ролі застосунку hrm_app (якщо роль існує в середовищі);
-- 2) тригер забороняє UPDATE/DELETE/TRUNCATE навіть власнику таблиці;
-- 3) на проді застосунок підключається не власником схеми (роль hrm_app лише з INSERT, SELECT).
revoke update, delete, truncate on audit.change_log from public;
do $$ begin
  if exists (select 1 from pg_roles where rolname = 'hrm_app') then
    revoke update, delete, truncate on audit.change_log from hrm_app;
    grant select, insert on audit.change_log to hrm_app;
  end if;
end $$;");

            migrationBuilder.Sql(@"create or replace function audit.forbid_change_log_modification() returns trigger language plpgsql as $$
begin
  raise exception 'audit.change_log доступний лише для вставки';
end $$;");

            migrationBuilder.Sql(@"drop trigger if exists change_log_insert_only on audit.change_log;
create trigger change_log_insert_only before update or delete on audit.change_log
  for each row execute function audit.forbid_change_log_modification();");

            migrationBuilder.Sql(@"drop trigger if exists change_log_no_truncate on audit.change_log;
create trigger change_log_no_truncate before truncate on audit.change_log
  for each statement execute function audit.forbid_change_log_modification();");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "change_log",
                schema: "audit");
        }
    }
}
