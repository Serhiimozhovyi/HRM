using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "settings");

            migrationBuilder.CreateTable(
                name: "feature_toggle",
                schema: "settings",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    ticket = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    purpose = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_feature_toggle", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "setting",
                schema: "settings",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    value = table.Column<string>(type: "text", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_setting", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_feature_toggle_key",
                schema: "settings",
                table: "feature_toggle",
                column: "key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_setting_key",
                schema: "settings",
                table: "setting",
                column: "key",
                unique: true);

            // -- Довідник тоглів (ADR-0006): ідемпотентно, усі вимкнено; Local вмикає Migrator.

            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:org.import')::uuid, 'org.import', '—', 'Імпорт оргструктури з Excel', 'Дозволяє завантажувати файл оргструктури й штатного розкладу (до підключення 1С). Вимкнено — ендпоінт повертає 404.', false, now()) on conflict (key) do nothing;");

            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:recruiting.requisitions')::uuid, 'recruiting.requisitions', '—', 'Заявки на підбір', 'Вмикає заявки на підбір і вакансії (створення зі штатної одиниці, подання, погодження). Вимкнено — ендпоінти повертають 404.', false, now()) on conflict (key) do nothing;");

            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:notifications.email')::uuid, 'notifications.email', '—', 'Надсилання email', 'Вмикає джобу, яка надсилає листи з черги notify.email_outbox через SMTP. Вимкнено — листи накопичуються в черзі.', false, now()) on conflict (key) do nothing;");

            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:platform.outbox-dispatch')::uuid, 'platform.outbox-dispatch', '—', 'Доставка подій outbox', 'Вмикає джобу, яка доставляє інтеграційні події підписникам. Вимкнено — події накопичуються в outbox.', false, now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "feature_toggle",
                schema: "settings");

            migrationBuilder.DropTable(
                name: "setting",
                schema: "settings");
        }
    }
}
