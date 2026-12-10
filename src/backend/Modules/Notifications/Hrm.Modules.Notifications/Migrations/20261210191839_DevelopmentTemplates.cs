using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class DevelopmentTemplates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Розвиток персоналу, зріз 1: шаблони повідомлень працівнику й керівнику (без ПІБ у листі керівнику, SDR-0001).
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.assigned:inapp')::uuid, 'development.assigned', 'inapp', 'Вам призначено курс', 'Вам призначено курс «{{ course }}». Дедлайн: {{ date }}. Моє навчання: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.assigned:email')::uuid, 'development.assigned', 'email', 'Вам призначено курс', E'Вам призначено курс «{{ course }}». Дедлайн: {{ date }}. Моє навчання: {{ link }}\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.due-soon:inapp')::uuid, 'development.due-soon', 'inapp', 'Наближається дедлайн курсу', 'До завершення курсу «{{ course }}» залишилось днів: {{ days }} (до {{ date }}). Моє навчання: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.due-soon:email')::uuid, 'development.due-soon', 'email', 'Наближається дедлайн курсу', E'До завершення курсу «{{ course }}» залишилось днів: {{ days }} (до {{ date }}). Моє навчання: {{ link }}\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.overdue:inapp')::uuid, 'development.overdue', 'inapp', 'Строк курсу минув', 'Строк проходження курсу «{{ course }}» минув {{ date }}. Моє навчання: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.overdue:email')::uuid, 'development.overdue', 'email', 'Строк курсу минув', E'Строк проходження курсу «{{ course }}» минув {{ date }}. Моє навчання: {{ link }}\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.team-digest:inapp')::uuid, 'development.team-digest', 'inapp', 'Навчання команди: прострочені курси', 'У команді ({{ department }}) прострочених обов''язкових курсів: {{ count }}. Без облікового запису: {{ no_account }}. Деталі: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.team-digest:email')::uuid, 'development.team-digest', 'email', 'Навчання команди: прострочені курси', E'У команді ({{ department }}) прострочених обов''язкових курсів: {{ count }}. Без облікового запису: {{ no_account }}. Деталі: {{ link }}\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.request:inapp')::uuid, 'development.request', 'inapp', 'Запит на навчання', 'Погоджено запит на навчання {{ course }} (підрозділ {{ department }}). Опрацювати: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.request:email')::uuid, 'development.request', 'email', 'Запит на навчання', E'Погоджено запит на навчання {{ course }} (підрозділ {{ department }}). Опрацювати: {{ link }}\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");

        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from notify.template where code like 'development.%';");

        }
    }
}
