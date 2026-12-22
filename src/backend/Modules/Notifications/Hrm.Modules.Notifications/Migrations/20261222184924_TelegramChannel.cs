using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Hrm.Modules.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class TelegramChannel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "telegram_code",
                schema: "notify",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    person_id = table.Column<Guid>(type: "uuid", nullable: true),
                    code_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_telegram_code", x => x.id);
                    table.CheckConstraint("ck_telegram_code_subject", "(user_id is null) <> (person_id is null)");
                });

            migrationBuilder.CreateTable(
                name: "telegram_link",
                schema: "notify",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    person_id = table.Column<Guid>(type: "uuid", nullable: true),
                    chat_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    consent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    consent_version = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_telegram_link", x => x.id);
                    table.CheckConstraint("ck_telegram_link_subject", "(user_id is null) <> (person_id is null)");
                });

            migrationBuilder.CreateTable(
                name: "telegram_outbox",
                schema: "notify",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    target = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    template_code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    text = table.Column<string>(type: "text", nullable: false),
                    dedupe_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    next_attempt_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    last_error = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    publication_id = table.Column<Guid>(type: "uuid", nullable: true),
                    external_url = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    reported_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_telegram_outbox", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "telegram_stub_message",
                schema: "notify",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    inbound = table.Column<bool>(type: "boolean", nullable: false),
                    chat_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    text = table.Column<string>(type: "text", nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    handled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_telegram_stub_message", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_telegram_code_code_hash",
                schema: "notify",
                table: "telegram_code",
                column: "code_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_telegram_code_person_id",
                schema: "notify",
                table: "telegram_code",
                column: "person_id");

            migrationBuilder.CreateIndex(
                name: "ix_telegram_code_user_id",
                schema: "notify",
                table: "telegram_code",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_telegram_link_chat_id",
                schema: "notify",
                table: "telegram_link",
                column: "chat_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_telegram_link_person_id",
                schema: "notify",
                table: "telegram_link",
                column: "person_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_telegram_link_user_id",
                schema: "notify",
                table: "telegram_link",
                column: "user_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_telegram_outbox_publication_id",
                schema: "notify",
                table: "telegram_outbox",
                column: "publication_id",
                filter: "publication_id is not null");

            migrationBuilder.CreateIndex(
                name: "ix_telegram_outbox_status_next_attempt_at",
                schema: "notify",
                table: "telegram_outbox",
                columns: new[] { "status", "next_attempt_at" });

            migrationBuilder.CreateIndex(
                name: "ix_telegram_outbox_target_dedupe_key",
                schema: "notify",
                table: "telegram_outbox",
                columns: new[] { "target", "dedupe_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_telegram_stub_message_id",
                schema: "notify",
                table: "telegram_stub_message",
                column: "id",
                filter: "inbound and handled_at is null");

            // Білий список шаблонів Telegram: без ПІБ, балів, причин і посилань (ADR-0040).
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.assigned:telegram')::uuid, 'development.assigned', 'telegram', 'Навчання', 'Вам призначено навчання: {{ course }}.{{ if date }} Завершіть до {{ date }}.{{ end }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.due-soon:telegram')::uuid, 'development.due-soon', 'telegram', 'Навчання', 'Нагадування: навчання {{ course }} треба завершити до {{ date }}.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.event-reminder:telegram')::uuid, 'development.event-reminder', 'telegram', 'Навчання', 'Нагадування: {{ date }} о {{ time }} — навчання {{ course }}. Місце дізнайтеся у відповідального або в HRM.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:onboarding.task-due-soon:telegram')::uuid, 'onboarding.task-due-soon', 'telegram', 'Адаптація', 'У вашому плані адаптації є пункт зі строком {{ date }}. Відкрийте «Мій план» у HRM або запитайте наставника.', now()) on conflict (code, channel) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from notify.template where channel = 'telegram';");

            migrationBuilder.DropTable(
                name: "telegram_code",
                schema: "notify");

            migrationBuilder.DropTable(
                name: "telegram_link",
                schema: "notify");

            migrationBuilder.DropTable(
                name: "telegram_outbox",
                schema: "notify");

            migrationBuilder.DropTable(
                name: "telegram_stub_message",
                schema: "notify");
        }
    }
}
