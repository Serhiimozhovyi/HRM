using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class PayrollToggles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Контроль ФОП (БВ-9, TDD payroll-control): тогли вимкнені (Local вмикає LocalSeeder), поріг алерту — будь-яке перевищення, як у БВ-14.
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:comp.payroll')::uuid, 'comp.payroll', 'БВ-9', 'Контроль ФОП', 'Завантаження бюджету й зведених нарахувань, сторінка «Контроль ФОП», місячний звіт, сигнал для алерту payroll-over-budget. Потребує comp.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:comp.payroll-ai')::uuid, 'comp.payroll-ai', 'БВ-9', 'AI-аналіз ФОП', 'AI-задача compensation.payroll-analysis: лише агреговані суми груп від порогу, без ПІБ. Потребує comp.payroll і ai.tasks.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:reports.alert.payroll-over-pct')::uuid, 'reports.alert.payroll-over-pct', '0', now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.setting where key = 'reports.alert.payroll-over-pct';");
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key in ('comp.payroll', 'comp.payroll-ai');");
        }
    }
}
