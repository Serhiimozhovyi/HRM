using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class TrainingRatingSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Оцінка навчання учасниками (БВ-3): увімкнено; діє лише разом із development.events. Поріг і строки — припущення (Q-367).
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:development.rating')::uuid, 'development.rating', '—', 'Оцінка навчання учасниками', 'Присутній на заході оцінює його від 1 до 5 і може додати коментар; один раз HRM про це нагадує. Координатор навчання бачить кількість оцінок, а середнє й коментарі лише коли оцінок достатньо, без імен. Потребує development.events. Вимкнено — оцінювання немає, зібране лишається.', true, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:development.rating.window-days')::uuid, 'development.rating.window-days', '30', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:development.rating.reminder-days')::uuid, 'development.rating.reminder-days', '1', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:development.rating.min-count')::uuid, 'development.rating.min-count', '3', now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.setting where key like 'development.rating.%';");
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key = 'development.rating';");
        }
    }
}
