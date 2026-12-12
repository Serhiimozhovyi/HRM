using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class HrEventExchangeSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Кадрові події, PR 3 (TDD hr-events-orders): звірка з копією 1С (тогл вимкнено; Local вмикає LocalSeeder) межа спроб адаптера 1С/DocNet і межа очікування «ще обробляється» (рев'ю PR 3).
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:hr-events.reconcile')::uuid, 'hr-events.reconcile', '—', 'Звірка кадрових подій з копією 1С', 'Після імпорту Org і щоночі (джоба hr-events-nightly, 03:25) закриває крок «Зміна в копії 1С» прийому, переведення й звільнення, якщо копія 1С показує зміну з датою події; інша дата чи посада — позначка розбіжності й повідомлення кадровику без закриття. Потребує тоглу hr-events. Вимкнено — крок закривається лише вручну.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:hr-events.adapter-max-attempts')::uuid, 'hr-events.adapter-max-attempts', '5', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:hr-events.adapter-wait-days')::uuid, 'hr-events.adapter-wait-days', '5', now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.setting where key = 'hr-events.adapter-wait-days';");
            migrationBuilder.Sql(@"delete from settings.setting where key = 'hr-events.adapter-max-attempts';");
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key = 'hr-events.reconcile';");
        }
    }
}
