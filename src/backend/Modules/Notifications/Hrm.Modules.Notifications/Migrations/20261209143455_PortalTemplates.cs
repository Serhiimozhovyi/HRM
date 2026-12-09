using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class PortalTemplates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // -- Шаблони Scriban зрізу 2 (українською, припущення — підтвердити з рекрутингом). Ідемпотентно за (code, channel).
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:portal.questionnaire-link:email')::uuid, 'portal.questionnaire-link', 'email', 'Анкета кандидата — {{ vacancy }}', E'Добрий день, {{ candidate_name }}!\n\nДля розгляду вашої кандидатури на вакансію «{{ vacancy }}» ({{ department }}) просимо заповнити електронну анкету за посиланням:\n{{ link }}\n\nПосилання діє до {{ expires_at }}. Щоб відкрити анкету, потрібно підтвердити адресу електронної пошти кодом, який надійде окремим листом. Не передавайте посилання іншим особам.\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");

            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:portal.otp:email')::uuid, 'portal.otp', 'email', 'Код підтвердження для анкети', E'Добрий день!\n\nВаш код підтвердження для входу в анкету: {{ code }}\n\nКод діє {{ minutes }} хвилин. Якщо ви не запитували код, просто проігноруйте цей лист і нікому не повідомляйте код.\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("delete from notify.template where code in ('portal.questionnaire-link', 'portal.otp');");
        }
    }
}
