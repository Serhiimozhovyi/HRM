using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class HrEventFeedSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Кадрові події, PR 4 (TDD hr-events-orders): стрічка справ Onboarding (тогл вимкнено; Local вмикає LocalSeeder), давність справ для стрічки й ретенція
            // («припущення — підтвердити», Q-208).
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:hr-events.onboarding')::uuid, 'hr-events.onboarding', '—', 'Кадрові події зі справ Onboarding', 'Кожні 15 хвилин (джоба hr-events-sync, фаза feed) відкриває кадрові події прийому й звільнення зі справ Onboarding за 90 днів або приєднує справу до ручної події; «наказ оформлено» в справі закриває крок «Наказ у 1С», а наказ, внесений у події, ставить «наказ оформлено» в справі звільнення й закриває пункти кроків 4 і 5 справи адаптації; вхідні Onboarding про наказ і дату з Org для справи з подією не показуються. Потребує тоглу hr-events. Вимкнено — справи й вхідні Onboarding працюють як до зрізу.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:hr-events.sync-lookback-days')::uuid, 'hr-events.sync-lookback-days', '90', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:hr-events.retention-days')::uuid, 'hr-events.retention-days', '1095', now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.setting where key = 'hr-events.retention-days';");
            migrationBuilder.Sql(@"delete from settings.setting where key = 'hr-events.sync-lookback-days';");
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key = 'hr-events.onboarding';");
        }
    }
}
