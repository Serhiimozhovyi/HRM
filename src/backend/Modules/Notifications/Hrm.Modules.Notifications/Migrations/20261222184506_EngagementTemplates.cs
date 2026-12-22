using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class EngagementTemplates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:engagement.enps-opened:inapp')::uuid, 'engagement.enps-opened', 'inapp', 'Анонімне опитування команди', 'Дайте відповідь на одне запитання до {{ ends_on }}. Хто як відповів, не побачить ніхто.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:engagement.enps-reminder:inapp')::uuid, 'engagement.enps-reminder', 'inapp', 'Опитування триває до {{ ends_on }}', 'Якщо ви вже відповіли, дякуємо. Нагадування отримують усі, бо система не показує, хто відповів.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:engagement.agenda-reminder:inapp')::uuid, 'engagement.agenda-reminder', 'inapp', 'Нагадування: {{ kind }} {{ at }}', 'Подробиці у вашому календарі.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:offboarding.intent-submitted:inapp')::uuid, 'offboarding.intent-submitted', 'inapp', 'Нове конфіденційне звернення працівника', 'Відкрийте його, коли поруч нікого немає.', now()) on conflict (code, channel) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from notify.template where code in ('engagement.enps-opened', 'engagement.enps-reminder', 'engagement.agenda-reminder', 'offboarding.intent-submitted');");
        }
    }
}
