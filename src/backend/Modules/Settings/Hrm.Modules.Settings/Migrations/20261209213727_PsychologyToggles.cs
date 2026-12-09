using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class PsychologyToggles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // -- Тогли й налаштування зрізу «Психологічна підтримка» (TDD psych-consultations): ідемпотентно, усі тогли вимкнено.
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:psych')::uuid, 'psych', '—', 'Психологічна підтримка', 'Вмикає кабінет психолога й запис працівників: розклад, картки консультацій. Вимкнено — ендпоінти /api/v1/psych відповідають 404. Вмикати лише після перевірки ролей БД (deploy/README.md).', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:psych.self-booking')::uuid, 'psych.self-booking', '—', 'Самозапис працівників на консультацію', 'Дозволяє працівнику бачити вільні слоти й записуватись, переносити та скасовувати запис. Вимкнено — записує лише психолог.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:psych.reminders')::uuid, 'psych.reminders', '—', 'Нагадування про консультації', 'Вмикає джобу psych-reminders: нагадування за день і за 2 години (лише дата, час і формат). Вимкнено — джоба нічого не робить.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:psych.stats')::uuid, 'psych.stats', '—', 'Агрегована статистика для HR', 'Показує HR і керівництву агрегати по підприємствах (без імен; групи менше за поріг приховано). Вимкнено — ендпоінт відповідає 404.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:psych.retention')::uuid, 'psych.retention', '—', 'Ретенція даних психологічної підтримки', 'Вмикає нічну джобу psych-retention: знищує картки старші за Settings psych.retention.years (3 роки) і журнали. Вимкнено — джоба лише попереджає в логах.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:psych.booking.horizon-days')::uuid, 'psych.booking.horizon-days', '30', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:psych.booking.min-lead-hours')::uuid, 'psych.booking.min-lead-hours', '2', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:psych.booking.cancel-min-hours')::uuid, 'psych.booking.cancel-min-hours', '2', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:psych.booking.max-active')::uuid, 'psych.booking.max-active', '2', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:psych.slot.default-minutes')::uuid, 'psych.slot.default-minutes', '50', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:psych.reminder.offsets-minutes')::uuid, 'psych.reminder.offsets-minutes', '1440,120', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:psych.stats.min-group')::uuid, 'psych.stats.min-group', '5', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:psych.retention.years')::uuid, 'psych.retention.years', '3', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:psych.retention.notice-days')::uuid, 'psych.retention.notice-days', '30', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:psych.cancelled-booking-retention-days')::uuid, 'psych.cancelled-booking-retention-days', '90', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:psych.consent-version')::uuid, 'psych.consent-version', '1', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:notify.care-retention-days')::uuid, 'notify.care-retention-days', '30', now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("delete from settings.feature_toggle where key in ('psych', 'psych.self-booking', 'psych.reminders', 'psych.stats', 'psych.retention'); delete from settings.setting where key in ('psych.booking.horizon-days', 'psych.booking.min-lead-hours', 'psych.booking.cancel-min-hours', 'psych.booking.max-active', 'psych.slot.default-minutes', 'psych.reminder.offsets-minutes', 'psych.stats.min-group', 'psych.retention.years', 'psych.retention.notice-days', 'psych.cancelled-booking-retention-days', 'psych.consent-version', 'notify.care-retention-days');");
        }
    }
}
