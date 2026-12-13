using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class PsychGroupFeedback : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Психологія, зріз 3, PR 5: тогли анонімного опитування (налаштування feedback-days і feedback-comments-min — у PsychGroups).
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:psych.groups.feedback')::uuid, 'psych.groups.feedback', '—', 'Анонімне опитування після заходу', 'Після проведення заходу учасникам «був» відкривається вікно оцінки 1–5 (psych.groups.feedback-days); відповіді без зв''язку з людиною, результати — лише після закриття вікна й від порогу psych.stats.min-group (ADR-0026). Вимкнено — ендпоінти опитування відповідають 404, джоба psych-group-feedback нічого не робить.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:psych.groups.feedback-comments')::uuid, 'psych.groups.feedback-comments', '—', 'Коментарі в анонімному опитуванні', 'Дозволяє необов''язковий коментар в опитуванні після заходу; ведучий і головний бачать коментарі перемішаними від psych.groups.feedback-comments-min відповідей (стиль тексту в малій групі видає автора). Вимкнено — коментар не приймається й не показується.', false, now()) on conflict (key) do nothing;");
            // ADR-0027: найдовше очікування неповного пакета голосів у черзі перед перенесенням у буфер.
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:psych.groups.feedback-flush-hours')::uuid, 'psych.groups.feedback-flush-hours', '24', now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.setting where key = 'psych.groups.feedback-flush-hours';");
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key in ('psych.groups.feedback', 'psych.groups.feedback-comments');");
        }
    }
}
