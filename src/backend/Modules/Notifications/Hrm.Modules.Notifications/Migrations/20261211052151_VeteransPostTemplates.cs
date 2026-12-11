using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class VeteransPostTemplates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Ветеранський напрям, PR 3: чернетки й збій моніторингу — лише в застосунку (кількість і посилання); погоджений допис — публічний зміст без ПД (email і в застосунку).
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:veterans.drafts-ready:inapp')::uuid, 'veterans.drafts-ready', 'inapp', 'Нові чернетки дописів', 'AI-моніторинг підготував чернетки дописів: {{ count }}. Вони публікуються лише після погодження. Відкрити: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:veterans.monitoring-failed:inapp')::uuid, 'veterans.monitoring-failed', 'inapp', 'Моніторинг джерел не виконано', 'AI-задачу моніторингу не виконано. Перевірте журнал запусків або запустіть повторно; дописи можна готувати вручну. Відкрити: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:veterans.post:inapp')::uuid, 'veterans.post', 'inapp', '{{ postTitle }}', E'{{ postText }}

Офіційне джерело: {{ sourceUrl }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:veterans.post:email')::uuid, 'veterans.post', 'email', '{{ postTitle }}', E'{{ postText }}

Офіційне джерело: {{ sourceUrl }}

Ви отримали цей лист, бо погодились отримувати корисні дописи ветеранського напряму. Щоб відписатися, зверніться до координатора супроводу.', now()) on conflict (code, channel) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from notify.template where code in ('veterans.drafts-ready', 'veterans.monitoring-failed', 'veterans.post');");
        }
    }
}
