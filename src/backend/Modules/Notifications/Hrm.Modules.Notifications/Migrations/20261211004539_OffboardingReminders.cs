using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class OffboardingReminders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:offboarding.assignees-reminded:inapp')::uuid, 'offboarding.assignees-reminded', 'inapp', 'Нагадування: пункти звільнення, {{ leaver_name }}', E'Для вас є відкриті пункти обхідного листа ({{ count }}): {{ tasks }}. Працівник: {{ leaver_name }} ({{ position }}, {{ department }}), останній день {{ last_day }}. Відкрийте: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:offboarding.assignees-reminded:email')::uuid, 'offboarding.assignees-reminded', 'email', 'Нагадування: пункти звільнення, {{ leaver_name }}', E'Для вас є відкриті пункти обхідного листа ({{ count }}): {{ tasks }}. Працівник: {{ leaver_name }} ({{ position }}, {{ department }}), останній день {{ last_day }}. Відкрийте: {{ link }}\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from notify.template where code = 'offboarding.assignees-reminded';");
        }
    }
}
