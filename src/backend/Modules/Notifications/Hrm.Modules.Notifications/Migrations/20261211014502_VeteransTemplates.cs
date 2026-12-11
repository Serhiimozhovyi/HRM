using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class VeteransTemplates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Ветеранський напрям, зріз 1: шаблони лише з кодом картки, номером запиту й датами (без ПІБ, теми й категорії; SDR-0001, ADR-0020 п. 3).
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:veterans.next-action-due:inapp')::uuid, 'veterans.next-action-due', 'inapp', 'Нагадування: наступна дія', 'Строк наступної дії за запитом {{ requestNumber }} ({{ caseCode }}): {{ dueOn }}. Відкрити: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:veterans.next-action-due:email')::uuid, 'veterans.next-action-due', 'email', 'Нагадування: наступна дія', E'Строк наступної дії за запитом {{ requestNumber }} ({{ caseCode }}): {{ dueOn }}. Відкрити: {{ link }}

Цей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:veterans.next-action-overdue:inapp')::uuid, 'veterans.next-action-overdue', 'inapp', 'Строк наступної дії минув', 'Строк наступної дії за запитом {{ requestNumber }} ({{ caseCode }}) минув {{ dueOn }}. Відкрити: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:veterans.next-action-overdue:email')::uuid, 'veterans.next-action-overdue', 'email', 'Строк наступної дії минув', E'Строк наступної дії за запитом {{ requestNumber }} ({{ caseCode }}) минув {{ dueOn }}. Відкрити: {{ link }}

Цей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:veterans.meeting-soon:inapp')::uuid, 'veterans.meeting-soon', 'inapp', 'Нагадування: зустріч', 'Наближається зустріч за карткою {{ caseCode }}: {{ meetingOn }}. Відкрити: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:veterans.meeting-soon:email')::uuid, 'veterans.meeting-soon', 'email', 'Нагадування: зустріч', E'Наближається зустріч за карткою {{ caseCode }}: {{ meetingOn }}. Відкрити: {{ link }}

Цей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:veterans.case-handed-over:inapp')::uuid, 'veterans.case-handed-over', 'inapp', 'Вам передано картку', 'Вам передано картку {{ caseCode }}. Відкрити: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:veterans.case-handed-over:email')::uuid, 'veterans.case-handed-over', 'email', 'Вам передано картку', E'Вам передано картку {{ caseCode }}. Відкрити: {{ link }}

Цей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from notify.template where code like 'veterans.%';");
        }
    }
}
