using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class HrMetricsSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // HR-метрики, PR 1 (TDD hr-metrics-payroll): спільний поріг малих груп платформи. Значення offboarding.analytics-min-group переноситься в
            // platform.analytics-min-group (не нижче 5), старий ключ видаляється: аналітика звільнень Onboarding і метрики Reports читають один поріг.
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at)
select md5('settings.setting:platform.analytics-min-group')::uuid, 'platform.analytics-min-group',
       coalesce((select value from settings.setting where key = 'offboarding.analytics-min-group'), '5'), now()
on conflict (key) do nothing;");
            migrationBuilder.Sql(@"delete from settings.setting where key = 'offboarding.analytics-min-group';");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:platform.analytics-month-close-day')::uuid, 'platform.analytics-month-close-day', '5', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:reports')::uuid, 'reports', '—', 'Звіти й HR-метрики', 'Модуль: ендпоінти /api/v1/reports, обробник org.imported, джоба reports-snapshot.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:reports.hr-metrics')::uuid, 'reports.hr-metrics', '—', 'Знімки й API HR-метрик', 'Щомісячні знімки, ручна перебудова й API /reports/hr-metrics. Потребує reports.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:reports.military')::uuid, 'reports.military', '—', 'Військові лічильники в HR-метриках', 'Лічильники військового обліку рівня підприємства (ADR-0017). Потребує reports і hr-military.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:reports.backfill-months')::uuid, 'reports.backfill-months', '24', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:reports.snapshot-retention-months')::uuid, 'reports.snapshot-retention-months', '60', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:reports.early-leave-days')::uuid, 'reports.early-leave-days', '90', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:reports.long-absence-days')::uuid, 'reports.long-absence-days', '30', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:reports.exit-category-map')::uuid, 'reports.exit-category-map', 'voluntary:voluntary,mutual:voluntary,involuntary:involuntary,probation_failed:involuntary,fixed_term_end:involuntary,other:unknown', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:reports.exit-basis-map')::uuid, 'reports.exit-basis-map', 'kzpp-38:voluntary,kzpp-39:voluntary,kzpp-36-1:voluntary,kzpp-36-2:involuntary,kzpp-40-*:involuntary,kzpp-41:involuntary,kzpp-28:involuntary', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:reports.sensitive-depths')::uuid, 'reports.sensitive-depths', '1,2', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:reports.max-cells')::uuid, 'reports.max-cells', '300', now()) on conflict (key) do nothing;");

        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at)
select md5('settings.setting:offboarding.analytics-min-group')::uuid, 'offboarding.analytics-min-group',
       coalesce((select value from settings.setting where key = 'platform.analytics-min-group'), '5'), now()
on conflict (key) do nothing;");
            migrationBuilder.Sql(@"delete from settings.setting where key in ('platform.analytics-min-group', 'platform.analytics-month-close-day', 'reports.backfill-months',
'reports.snapshot-retention-months', 'reports.early-leave-days', 'reports.long-absence-days', 'reports.exit-category-map', 'reports.exit-basis-map',
'reports.sensitive-depths', 'reports.max-cells');");
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key in ('reports', 'reports.hr-metrics', 'reports.military');");

        }
    }
}
