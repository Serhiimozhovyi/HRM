using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class PayrollAlertTemplate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Алерт «ФОП вище бюджету» (БВ-14): лише в застосунку, відсоток без сум (білий список ReportsTemplateCodes.AllowedModelKeys).
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:reports.alert-payroll-over-budget:inapp')::uuid, 'reports.alert-payroll-over-budget', 'inapp', 'ФОП вище бюджету', 'ФОП підрозділу {{ department }} ({{ enterprise }}) за {{ month }} вищий за бюджет на {{ value }} %. Відкрити: {{ link }}', now()) on conflict (code, channel) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from notify.template where code = 'reports.alert-payroll-over-budget';");
        }
    }
}
