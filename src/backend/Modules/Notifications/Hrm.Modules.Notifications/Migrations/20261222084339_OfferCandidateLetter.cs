using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class OfferCandidateLetter : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Лист кандидату з умовами погодженого оферу (Q-302: суму підставляє сервер) і результат для рекрутера й керівника — без ПІБ, суми й причини відмови.
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:recruiting.offer.candidate:email')::uuid, 'recruiting.offer.candidate', 'email', 'Пропозиція роботи: {{ position }}', E'Добрий день, {{ candidate_name }}!\n\nПропонуємо вам роботу на посаді «{{ position }}» ({{ department }}).\n\nДата виходу: {{ start_date }}\nОклад: {{ salary }}\n{{ if probation != """" }}Випробувальний строк: {{ probation }}\n{{ end }}{{ if conditions != """" }}Інші умови: {{ conditions }}\n{{ end }}\nПовідомте, будь ласка, своє рішення рекрутеру до {{ respond_by }} включно.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:recruiting.offer.response:inapp')::uuid, 'recruiting.offer.response', 'inapp', 'Офер, {{ position }}: {{ result }}', E'Офер на посаду «{{ position }}» ({{ department }}): {{ result }}. Подробиці: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:recruiting.offer.response:email')::uuid, 'recruiting.offer.response', 'email', 'Офер, {{ position }}: {{ result }}', E'Офер на посаду «{{ position }}» ({{ department }}): {{ result }}. Подробиці: {{ link }}\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from notify.template where code in ('recruiting.offer.candidate', 'recruiting.offer.response');");
        }
    }
}
