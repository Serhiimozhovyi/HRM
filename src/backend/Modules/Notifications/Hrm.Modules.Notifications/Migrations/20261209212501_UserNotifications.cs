using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class UserNotifications : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "template_code",
                schema: "notify",
                table: "inbox_item",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "template_code",
                schema: "notify",
                table: "email_outbox",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_inbox_item_template_code",
                schema: "notify",
                table: "inbox_item",
                column: "template_code",
                filter: "template_code is not null");

            // Шаблони «турботи» (TDD психології): без імен, тематики й опису, без слова «психолог»; змінні лише date, time, format.
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:care.booking-confirmed:inapp')::uuid, 'care.booking-confirmed', 'inapp', 'Запис підтверджено', E'Запис на {{ date }} о {{ time }} ({{ format }}). Деталі — у розділі «Мої записи».', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:care.booking-confirmed:email')::uuid, 'care.booking-confirmed', 'email', 'Запис підтверджено', E'Запис на {{ date }} о {{ time }} ({{ format }}). Деталі — у розділі «Мої записи».\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:care.booking-cancelled:inapp')::uuid, 'care.booking-cancelled', 'inapp', 'Запис скасовано', E'Запис на {{ date }} о {{ time }} скасовано. Оберіть інший час у розділі «Мої записи».', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:care.booking-cancelled:email')::uuid, 'care.booking-cancelled', 'email', 'Запис скасовано', E'Запис на {{ date }} о {{ time }} скасовано. Оберіть інший час у розділі «Мої записи».\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:care.booking-rescheduled:inapp')::uuid, 'care.booking-rescheduled', 'inapp', 'Запис перенесено', E'Запис перенесено на {{ date }} о {{ time }} ({{ format }}). Деталі — у розділі «Мої записи».', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:care.booking-rescheduled:email')::uuid, 'care.booking-rescheduled', 'email', 'Запис перенесено', E'Запис перенесено на {{ date }} о {{ time }} ({{ format }}). Деталі — у розділі «Мої записи».\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:care.reminder:inapp')::uuid, 'care.reminder', 'inapp', 'Нагадування про запис', E'Нагадуємо про запис на {{ date }} о {{ time }} ({{ format }}). Деталі — у розділі «Мої записи».', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:care.reminder:email')::uuid, 'care.reminder', 'email', 'Нагадування про запис', E'Нагадуємо про запис на {{ date }} о {{ time }} ({{ format }}). Деталі — у розділі «Мої записи».\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:care.staff-new-booking:inapp')::uuid, 'care.staff-new-booking', 'inapp', 'Новий запис', E'Новий запис на {{ date }} о {{ time }}. Деталі — у розкладі.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:care.staff-new-booking:email')::uuid, 'care.staff-new-booking', 'email', 'Новий запис', E'Новий запис на {{ date }} о {{ time }}. Деталі — у розкладі.\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:care.staff-booking-cancelled:inapp')::uuid, 'care.staff-booking-cancelled', 'inapp', 'Запис скасовано', E'Запис на {{ date }} о {{ time }} скасовано. Деталі — у розкладі.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:care.staff-booking-cancelled:email')::uuid, 'care.staff-booking-cancelled', 'email', 'Запис скасовано', E'Запис на {{ date }} о {{ time }} скасовано. Деталі — у розкладі.\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("delete from notify.template where code like 'care.%';");
            migrationBuilder.DropIndex(
                name: "ix_inbox_item_template_code",
                schema: "notify",
                table: "inbox_item");

            migrationBuilder.DropColumn(
                name: "template_code",
                schema: "notify",
                table: "inbox_item");

            migrationBuilder.DropColumn(
                name: "template_code",
                schema: "notify",
                table: "email_outbox");
        }
    }
}
