using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class CompensationAlertsSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // HR-метрики, PR 2 «Оклади й алерти» (TDD hr-metrics-payroll): тогли вимкнені (Local вмикає LocalSeeder), значення за замовчуванням — як у коді.
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:reports.alerts')::uuid, 'reports.alerts', '—', 'Алерти HR-метрик', 'Нічна оцінка правил алертів, API /reports/hr-metrics/alerts, вхідні й повідомлення в застосунку. Потребує reports і reports.hr-metrics.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:comp')::uuid, 'comp', '—', 'Компенсації', 'Модуль: ендпоінти /api/v1/compensation, джоба comp-salary-snapshot.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:comp.salary')::uuid, 'comp.salary', '—', 'Зарплатні діапазони й оклади', 'Імпорт діапазонів C&B, знімок і статистика окладів, список нижче діапазону, сигнали для алертів. Потребує comp.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:reports.critical-functions')::uuid, 'reports.critical-functions', '', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:reports.alert.staffing-min-pct')::uuid, 'reports.alert.staffing-min-pct', '85', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:reports.alert.staffing-min-rate')::uuid, 'reports.alert.staffing-min-rate', '5', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:reports.alert.early-turnover-pct')::uuid, 'reports.alert.early-turnover-pct', '5', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:reports.alert.turnover-delta-pp')::uuid, 'reports.alert.turnover-delta-pp', '5', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:reports.alert.turnover-min-headcount')::uuid, 'reports.alert.turnover-min-headcount', '10', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:reports.alert.department-depth')::uuid, 'reports.alert.department-depth', '2', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:reports.alert.disabled')::uuid, 'reports.alert.disabled', '', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:reports.alert.fix-days')::uuid, 'reports.alert.fix-days', '14', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:comp.delete-max-percent')::uuid, 'comp.delete-max-percent', '20', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:comp.salary-retention-months')::uuid, 'comp.salary-retention-months', '60', now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.setting where key in ('reports.critical-functions', 'reports.alert.staffing-min-pct', 'reports.alert.staffing-min-rate', 'reports.alert.early-turnover-pct', 'reports.alert.turnover-delta-pp', 'reports.alert.turnover-min-headcount', 'reports.alert.department-depth', 'reports.alert.disabled', 'reports.alert.fix-days', 'comp.delete-max-percent', 'comp.salary-retention-months');");
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key in ('reports.alerts', 'comp', 'comp.salary');");
        }
    }
}
