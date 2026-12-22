using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class AssessmentTemplates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Розвиток персоналу, зріз 4: оцінка 360. Без ПІБ, назв сесій і оцінок (SDR-0001).
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.assessment-requested:inapp')::uuid, 'development.assessment-requested', 'inapp', 'Вас просять оцінити колег', 'Просимо заповнити анкети оцінювання: {{ count }}. Строк: до {{ date }}. Анкети: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.assessment-requested:email')::uuid, 'development.assessment-requested', 'email', 'Вас просять оцінити колег', E'Просимо заповнити анкети оцінювання: {{ count }}. Строк: до {{ date }}. Анкети: {{ link }}\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.assessment-due:inapp')::uuid, 'development.assessment-due', 'inapp', 'Анкети оцінювання: скоро завершення', 'Ще не заповнено анкет: {{ count }}. Збір відповідей триває до {{ date }}. Анкети: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.assessment-due:email')::uuid, 'development.assessment-due', 'email', 'Анкети оцінювання: скоро завершення', E'Ще не заповнено анкет: {{ count }}. Збір відповідей триває до {{ date }}. Анкети: {{ link }}\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.assessment-released:inapp')::uuid, 'development.assessment-released', 'inapp', 'Результат вашого оцінювання', 'Для вас відкрито результат оцінювання. Переглянути в HRM: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.assessment-released:email')::uuid, 'development.assessment-released', 'email', 'Результат вашого оцінювання', E'Для вас відкрито результат оцінювання. Переглянути в HRM: {{ link }}\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from notify.template where code in ('development.assessment-requested', 'development.assessment-due', 'development.assessment-released');");
        }
    }
}
