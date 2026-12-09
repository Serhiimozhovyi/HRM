using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Audit.Migrations
{
    /// <inheritdoc />
    public partial class AccessLog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "access_log",
                schema: "audit",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    entity_type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    action = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ip = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_access_log", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_access_log_entity_type_entity_id_occurred_at",
                schema: "audit",
                table: "access_log",
                columns: new[] { "entity_type", "entity_id", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ix_access_log_user_id_occurred_at",
                schema: "audit",
                table: "access_log",
                columns: new[] { "user_id", "occurred_at" });

            // Журнал доступу, як і change_log, лише на вставку: REVOKE, ролі hrm_app лише select/insert, тригери проти зміни.
            migrationBuilder.Sql(@"revoke update, delete, truncate on audit.access_log from public;
do $$ begin
  if exists (select 1 from pg_roles where rolname = 'hrm_app') then
    revoke update, delete, truncate on audit.access_log from hrm_app;
    grant select, insert on audit.access_log to hrm_app;
  end if;
end $$;");

            migrationBuilder.Sql(@"create or replace function audit.forbid_access_log_modification() returns trigger language plpgsql as $$
begin
  raise exception 'audit.access_log доступний лише для вставки';
end $$;");

            migrationBuilder.Sql(@"drop trigger if exists access_log_insert_only on audit.access_log;
create trigger access_log_insert_only before update or delete on audit.access_log
  for each row execute function audit.forbid_access_log_modification();");

            migrationBuilder.Sql(@"drop trigger if exists access_log_no_truncate on audit.access_log;
create trigger access_log_no_truncate before truncate on audit.access_log
  for each statement execute function audit.forbid_access_log_modification();");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "access_log",
                schema: "audit");

            migrationBuilder.Sql("drop function if exists audit.forbid_access_log_modification();");
        }
    }
}
