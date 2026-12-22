using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class PsychStaffDayTemplate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Нагадування психологу про консультації дня: лише дата, кількість і час першої, без імен, тем і слів про службу.
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:care.staff-day:inapp')::uuid, 'care.staff-day', 'inapp', 'Ваш розклад на сьогодні', E'На {{ date }} заплановано зустрічей: {{ count }}. Перша о {{ time }}. Подробиці у вашому розкладі.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:care.staff-day:email')::uuid, 'care.staff-day', 'email', 'Ваш розклад на сьогодні', E'На {{ date }} заплановано зустрічей: {{ count }}. Перша о {{ time }}. Подробиці у вашому розкладі.\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from notify.template where code = 'care.staff-day';");
        }
    }
}
