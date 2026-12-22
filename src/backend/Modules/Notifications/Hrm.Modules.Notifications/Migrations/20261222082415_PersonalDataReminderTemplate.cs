using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class PersonalDataReminderTemplate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // ТЗ 3 §19, Q-309: нагадування працівнику після прийому й щороку; без ПІБ і без даних працівника.
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:hr-admin.personal-data-reminder:inapp')::uuid, 'hr-admin.personal-data-reminder', 'inapp', 'Чи змінилися ваші облікові дані?', E'Повідомляйте кадрову службу про зміну прізвища, адреси проживання чи реєстрації, сімейного стану, освіти, телефону й документів. Якщо нічого не змінилося, робити нічого не потрібно.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:hr-admin.personal-data-reminder:email')::uuid, 'hr-admin.personal-data-reminder', 'email', 'Чи змінилися ваші облікові дані?', E'Повідомляйте кадрову службу про зміну прізвища, адреси проживання чи реєстрації, сімейного стану, освіти, телефону й документів. Якщо нічого не змінилося, робити нічого не потрібно.\n\nНе надсилайте копії документів у відповідь на цей лист. Його сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from notify.template where code = 'hr-admin.personal-data-reminder';");
        }
    }
}
