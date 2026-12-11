using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class ReportsAlertTemplates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Алерти HR-метрик (TDD hr-metrics-payroll, PR 2): лише в застосунку, без ПІБ і сум (білий список ReportsTemplateCodes.AllowedModelKeys).
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:reports.alert-staffing-critical:inapp')::uuid, 'reports.alert-staffing-critical', 'inapp', 'Укомплектованість критичної функції нижче порогу', 'Укомплектованість функції «{{ function }}» на підприємстві {{ enterprise }}: {{ value }} % (поріг {{ threshold }} %), {{ month }}. Відкрити: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:reports.alert-early-turnover:inapp')::uuid, 'reports.alert-early-turnover', 'inapp', 'Рання плинність вище порогу', 'Рання плинність на підприємстві {{ enterprise }} за 12 місяців: {{ value }} % (поріг {{ threshold }} %), {{ month }}. Відкрити: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:reports.alert-turnover-above-avg:inapp')::uuid, 'reports.alert-turnover-above-avg', 'inapp', 'Плинність підрозділу вища за середню', 'Плинність у підрозділі {{ department }} ({{ enterprise }}) за 12 місяців: {{ value }} % — вище порогу {{ threshold }} % (середня підприємства + різниця), {{ month }}. Відкрити: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:reports.alert-below-salary-range:inapp')::uuid, 'reports.alert-below-salary-range', 'inapp', 'Оклади нижче мінімуму діапазону', 'У підрозділі {{ department }} ({{ enterprise }}) окладів нижче мінімуму діапазону: {{ count }}, {{ month }}. Відкрити: {{ link }}', now()) on conflict (code, channel) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from notify.template where code in ('reports.alert-staffing-critical', 'reports.alert-early-turnover', 'reports.alert-turnover-above-avg', 'reports.alert-below-salary-range');");
        }
    }
}
