using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Psychology.Migrations
{
    /// <inheritdoc />
    public partial class ReviewFixes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "user_id",
                schema: "psych",
                table: "access_log",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<string>(
                name: "subject_hash",
                schema: "psych",
                table: "access_log",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            // Жорстка нижня межа строку журналів (TDD «Зміни після рев'ю»): Settings psych.retention.years пише hrm_app, тож
            // функція власника сама не дає скоротити строк менше ніж до 3 років. Права hrm_psych (execute) видає PsychRoleGrants.
            migrationBuilder.Sql(@"
create or replace function psych.purge_logs(retention_years integer) returns bigint
language plpgsql security definer set search_path = psych, pg_temp as $f$
declare
  cutoff timestamptz;
  n1 bigint;
  n2 bigint;
begin
  if retention_years is null or retention_years < 3 then
    raise exception 'Строк зберігання журналів — щонайменше 3 роки';
  end if;
  cutoff := now() - make_interval(years => retention_years);
  perform set_config('psych.purge', 'on', true);
  delete from psych.change_log where occurred_at < cutoff;
  get diagnostics n1 = row_count;
  delete from psych.access_log where occurred_at < cutoff;
  get diagnostics n2 = row_count;
  perform set_config('psych.purge', 'off', true);
  return n1 + n2;
end $f$;
revoke all on function psych.purge_logs(integer) from public;
");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
create or replace function psych.purge_logs(retention_years integer) returns bigint
language plpgsql security definer set search_path = psych, pg_temp as $f$
declare
  cutoff timestamptz;
  n1 bigint;
  n2 bigint;
begin
  if retention_years is null or retention_years < 1 then
    raise exception 'Строк зберігання журналів — щонайменше 1 рік';
  end if;
  cutoff := now() - make_interval(years => retention_years);
  perform set_config('psych.purge', 'on', true);
  delete from psych.change_log where occurred_at < cutoff;
  get diagnostics n1 = row_count;
  delete from psych.access_log where occurred_at < cutoff;
  get diagnostics n2 = row_count;
  perform set_config('psych.purge', 'off', true);
  return n1 + n2;
end $f$;
revoke all on function psych.purge_logs(integer) from public;
");

            migrationBuilder.DropColumn(
                name: "subject_hash",
                schema: "psych",
                table: "access_log");

            migrationBuilder.AlterColumn<Guid>(
                name: "user_id",
                schema: "psych",
                table: "access_log",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
