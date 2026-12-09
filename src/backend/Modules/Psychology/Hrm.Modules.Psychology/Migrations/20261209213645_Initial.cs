using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Psychology.Migrations
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "psych");

            migrationBuilder.CreateTable(
                name: "access_log",
                schema: "psych",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    staff_kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    action = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    entity_type = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    entity_ids = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    ip = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_access_log", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "change_log",
                schema: "psych",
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

            migrationBuilder.CreateTable(
                name: "client",
                schema: "psych",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    person_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    identity_protected = table.Column<string>(type: "text", nullable: false),
                    name_protected = table.Column<string>(type: "text", nullable: false),
                    org_snapshot_protected = table.Column<string>(type: "text", nullable: false),
                    enterprise_id = table.Column<Guid>(type: "uuid", nullable: true),
                    category = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    consent_version = table.Column<int>(type: "integer", nullable: false),
                    consent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    consent_source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    last_activity_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_client", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "inbox_message",
                schema: "psych",
                columns: table => new
                {
                    message_id = table.Column<Guid>(type: "uuid", nullable: false),
                    handler = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    processed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_inbox_message", x => new { x.message_id, x.handler });
                });

            migrationBuilder.CreateTable(
                name: "outbox_message",
                schema: "psych",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    type = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    payload = table.Column<string>(type: "jsonb", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    last_error = table.Column<string>(type: "text", nullable: true),
                    correlation_id = table.Column<string>(type: "text", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    next_attempt_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    processed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_outbox_message", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "staff",
                schema: "psych",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    display_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    formats = table.Column<List<string>>(type: "text[]", nullable: false),
                    office_location = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    about = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    added_by = table.Column<Guid>(type: "uuid", nullable: true),
                    deactivated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    deactivated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_staff", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "topic",
                schema: "psych",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    sort = table.Column<int>(type: "integer", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_topic", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "slot",
                schema: "psych",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    staff_id = table.Column<Guid>(type: "uuid", nullable: false),
                    starts_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    formats = table.Column<List<string>>(type: "text[]", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_slot", x => x.id);
                    table.ForeignKey(
                        name: "fk_slot_staff_staff_id",
                        column: x => x.staff_id,
                        principalSchema: "psych",
                        principalTable: "staff",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "booking",
                schema: "psych",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    slot_id = table.Column<Guid>(type: "uuid", nullable: false),
                    staff_id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_id = table.Column<Guid>(type: "uuid", nullable: false),
                    starts_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    format = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    request_protected = table.Column<string>(type: "text", nullable: true),
                    meeting_link_protected = table.Column<string>(type: "text", nullable: true),
                    rescheduled_from_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reminded_day_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    reminded2h_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cancelled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_booking", x => x.id);
                    table.ForeignKey(
                        name: "fk_booking_client_client_id",
                        column: x => x.client_id,
                        principalSchema: "psych",
                        principalTable: "client",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_booking_slot_slot_id",
                        column: x => x.slot_id,
                        principalSchema: "psych",
                        principalTable: "slot",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_booking_staff_staff_id",
                        column: x => x.staff_id,
                        principalSchema: "psych",
                        principalTable: "staff",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "consultation",
                schema: "psych",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    booking_id = table.Column<Guid>(type: "uuid", nullable: true),
                    client_id = table.Column<Guid>(type: "uuid", nullable: false),
                    staff_id = table.Column<Guid>(type: "uuid", nullable: false),
                    held_on = table.Column<DateOnly>(type: "date", nullable: false),
                    starts_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    format = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    visit_type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    category = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    topic_code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    veteran_stage = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    duration_min = table.Column<int>(type: "integer", nullable: true),
                    notes_protected = table.Column<string>(type: "text", nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    enterprise_id = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_consultation", x => x.id);
                    table.ForeignKey(
                        name: "fk_consultation_booking_booking_id",
                        column: x => x.booking_id,
                        principalSchema: "psych",
                        principalTable: "booking",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_consultation_client_client_id",
                        column: x => x.client_id,
                        principalSchema: "psych",
                        principalTable: "client",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_consultation_staff_staff_id",
                        column: x => x.staff_id,
                        principalSchema: "psych",
                        principalTable: "staff",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_access_log_occurred_at",
                schema: "psych",
                table: "access_log",
                column: "occurred_at");

            migrationBuilder.CreateIndex(
                name: "ix_access_log_user_id_occurred_at",
                schema: "psych",
                table: "access_log",
                columns: new[] { "user_id", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ix_booking_client_id",
                schema: "psych",
                table: "booking",
                column: "client_id");

            migrationBuilder.CreateIndex(
                name: "ix_booking_staff_id",
                schema: "psych",
                table: "booking",
                column: "staff_id");

            migrationBuilder.CreateIndex(
                name: "ix_booking_status_starts_at",
                schema: "psych",
                table: "booking",
                columns: new[] { "status", "starts_at" });

            migrationBuilder.CreateIndex(
                name: "ux_booking_slot_booked",
                schema: "psych",
                table: "booking",
                column: "slot_id",
                unique: true,
                filter: "status = 'booked'");

            migrationBuilder.CreateIndex(
                name: "ix_change_log_entity_type_entity_id_occurred_at",
                schema: "psych",
                table: "change_log",
                columns: new[] { "entity_type", "entity_id", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ix_client_enterprise_id",
                schema: "psych",
                table: "client",
                column: "enterprise_id");

            migrationBuilder.CreateIndex(
                name: "ux_client_person_hash",
                schema: "psych",
                table: "client",
                column: "person_hash",
                unique: true,
                filter: "person_hash is not null");

            migrationBuilder.CreateIndex(
                name: "ux_client_user_hash",
                schema: "psych",
                table: "client",
                column: "user_hash",
                unique: true,
                filter: "user_hash is not null");

            migrationBuilder.CreateIndex(
                name: "ix_consultation_client_id",
                schema: "psych",
                table: "consultation",
                column: "client_id");

            migrationBuilder.CreateIndex(
                name: "ix_consultation_enterprise_id_held_on",
                schema: "psych",
                table: "consultation",
                columns: new[] { "enterprise_id", "held_on" });

            migrationBuilder.CreateIndex(
                name: "ix_consultation_held_on",
                schema: "psych",
                table: "consultation",
                column: "held_on");

            migrationBuilder.CreateIndex(
                name: "ix_consultation_staff_id",
                schema: "psych",
                table: "consultation",
                column: "staff_id");

            migrationBuilder.CreateIndex(
                name: "ux_consultation_booking",
                schema: "psych",
                table: "consultation",
                column: "booking_id",
                unique: true,
                filter: "booking_id is not null");

            migrationBuilder.CreateIndex(
                name: "ix_outbox_message_status_next_attempt_at",
                schema: "psych",
                table: "outbox_message",
                columns: new[] { "status", "next_attempt_at" });

            migrationBuilder.CreateIndex(
                name: "ix_slot_starts_at",
                schema: "psych",
                table: "slot",
                column: "starts_at");

            migrationBuilder.CreateIndex(
                name: "ux_slot_staff_start",
                schema: "psych",
                table: "slot",
                columns: new[] { "staff_id", "starts_at" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_staff_user",
                schema: "psych",
                table: "staff",
                column: "user_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_topic_code",
                schema: "psych",
                table: "topic",
                column: "code",
                unique: true);

            // Журнали лише на вставку: update/delete/truncate блокує тригер, виняток — security definer-функція purge_logs (ретенція).
            migrationBuilder.Sql(@"
create function psych.deny_log_change() returns trigger language plpgsql as $f$
begin
  if tg_op = 'DELETE' and current_setting('psych.purge', true) = 'on' then
    return old;
  end if;
  raise exception 'psych.% призначено лише для вставки', tg_table_name using errcode = '42501';
end $f$;

create trigger trg_change_log_insert_only before update or delete on psych.change_log
  for each row execute function psych.deny_log_change();
create trigger trg_change_log_no_truncate before truncate on psych.change_log
  for each statement execute function psych.deny_log_change();
create trigger trg_access_log_insert_only before update or delete on psych.access_log
  for each row execute function psych.deny_log_change();
create trigger trg_access_log_no_truncate before truncate on psych.access_log
  for each statement execute function psych.deny_log_change();

-- Ретенція журналів: єдине місце, де рядки журналів видаляються (виконується правами власника, роль hrm_psych має лише execute).
create function psych.purge_logs(retention_years integer) returns bigint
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

            // Довідник тематик (агрегатна статистика; без змісту консультацій).
            migrationBuilder.Sql(@"
insert into psych.topic (id, code, title, active, sort, created_at) values
  (md5('psych.topic:stress')::uuid, 'stress', 'Стрес і перевантаження', true, 10, now()),
  (md5('psych.topic:anxiety')::uuid, 'anxiety', 'Тривожність', true, 20, now()),
  (md5('psych.topic:burnout')::uuid, 'burnout', 'Вигорання', true, 30, now()),
  (md5('psych.topic:relations')::uuid, 'relations', 'Стосунки та конфлікти', true, 40, now()),
  (md5('psych.topic:adaptation')::uuid, 'adaptation', 'Адаптація до змін і роботи', true, 50, now()),
  (md5('psych.topic:loss')::uuid, 'loss', 'Втрата й горе', true, 60, now()),
  (md5('psych.topic:other')::uuid, 'other', 'Інше', true, 90, now())
on conflict (code) do nothing;
");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("drop function if exists psych.purge_logs(integer); drop function if exists psych.deny_log_change() cascade;");
            migrationBuilder.DropTable(
                name: "access_log",
                schema: "psych");

            migrationBuilder.DropTable(
                name: "change_log",
                schema: "psych");

            migrationBuilder.DropTable(
                name: "consultation",
                schema: "psych");

            migrationBuilder.DropTable(
                name: "inbox_message",
                schema: "psych");

            migrationBuilder.DropTable(
                name: "outbox_message",
                schema: "psych");

            migrationBuilder.DropTable(
                name: "topic",
                schema: "psych");

            migrationBuilder.DropTable(
                name: "booking",
                schema: "psych");

            migrationBuilder.DropTable(
                name: "client",
                schema: "psych");

            migrationBuilder.DropTable(
                name: "slot",
                schema: "psych");

            migrationBuilder.DropTable(
                name: "staff",
                schema: "psych");
        }
    }
}
