using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class MonthlyReportTemplates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Розвиток персоналу, зріз 3 (ТЗ 8, БВ-19), PR 6: місячний звіт. Лише місяць, версія й посилання.
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.monthly-report:inapp')::uuid, 'development.monthly-report', 'inapp', 'Звіт про обов''язкове навчання', E'Звіт за {{ month }} сформовано. Завантажити: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.monthly-report:email')::uuid, 'development.monthly-report', 'email', 'Звіт про обов''язкове навчання', E'Звіт за {{ month }} сформовано. Завантажити: {{ link }}\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.monthly-report-corrected:inapp')::uuid, 'development.monthly-report-corrected', 'inapp', 'Звіт про обов''язкове навчання: виправлено', E'Дані за {{ month }} змінилися, сформовано виправлену версію {{ version }}. Завантажити: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.monthly-report-corrected:email')::uuid, 'development.monthly-report-corrected', 'email', 'Звіт про обов''язкове навчання: виправлено', E'Дані за {{ month }} змінилися, сформовано виправлену версію {{ version }}. Завантажити: {{ link }}\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from notify.template where code in ('development.monthly-report', 'development.monthly-report-corrected');");
        }
    }
}
