using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class HrEventMismatchTemplates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Кадрові події, PR 3: розбіжність з копією 1С — лист і в застосунку. Без ПІБ працівника, сум, дат і посад з копії.
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:hr-events.mismatch:inapp')::uuid, 'hr-events.mismatch', 'inapp', 'Розбіжність з копією 1С: {{ number }}', E'Кадрова подія {{ number }} ({{ kind }}) у підрозділі {{ department }}: {{ mismatch }}. Перевірте наказ у 1С або закрийте крок вручну з приміткою. Відкрити: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:hr-events.mismatch:email')::uuid, 'hr-events.mismatch', 'email', 'Розбіжність з копією 1С: {{ number }}', E'Кадрова подія {{ number }} ({{ kind }}) у підрозділі {{ department }}: {{ mismatch }}. Перевірте наказ у 1С або закрийте крок вручну з приміткою. Відкрити: {{ link }}\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from notify.template where code = 'hr-events.mismatch';");
        }
    }
}
