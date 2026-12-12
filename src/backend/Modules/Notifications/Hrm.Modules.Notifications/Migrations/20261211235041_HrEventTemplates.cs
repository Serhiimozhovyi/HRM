using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class HrEventTemplates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Кадрові події, PR 1: «відкрито» — лише в застосунку, «прострочено» — лист і в застосунку. Без ПІБ працівника, сум і приміток.
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:hr-events.opened:inapp')::uuid, 'hr-events.opened', 'inapp', 'Нова кадрова подія {{ number }}: {{ kind }}', E'Відкрито кадрову подію {{ number }} ({{ kind }}) у підрозділі {{ department }}. Перший крок: {{ step }}, термін {{ date }}. Відкрити: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:hr-events.step-overdue:inapp')::uuid, 'hr-events.step-overdue', 'inapp', 'Прострочено крок {{ step }}: {{ number }}', E'Кадрова подія {{ number }} ({{ kind }}) у підрозділі {{ department }}: крок «{{ step }}» прострочено (термін {{ date }}). Відкрити: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:hr-events.step-overdue:email')::uuid, 'hr-events.step-overdue', 'email', 'Прострочено крок {{ step }}: {{ number }}', E'Кадрова подія {{ number }} ({{ kind }}) у підрозділі {{ department }}: крок «{{ step }}» прострочено (термін {{ date }}). Відкрити: {{ link }}\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from notify.template where code in ('hr-events.opened', 'hr-events.step-overdue');");
        }
    }
}
