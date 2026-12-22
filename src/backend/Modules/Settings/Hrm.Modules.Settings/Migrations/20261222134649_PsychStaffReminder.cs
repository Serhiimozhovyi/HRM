using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class PsychStaffReminder : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Увімкнено одразу, але працює лише разом із psych і psych.reminders.
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:psych.staff-reminder')::uuid, 'psych.staff-reminder', '—', 'Нагадування психологу про консультації дня', 'Щоранку психолог отримує повідомлення з кількістю консультацій на сьогодні й часом першої, без імен і тем (час — psych.reminder.staff-time). Працює разом із psych.reminders. Вимкнено — повідомлення немає.', true, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:psych.reminder.staff-time')::uuid, 'psych.reminder.staff-time', '08:00', now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.setting where key = 'psych.reminder.staff-time';");
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key = 'psych.staff-reminder';");
        }
    }
}
