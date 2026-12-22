using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class WorkplaceDueTemplates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:onboarding.workplace-due:inapp')::uuid, 'onboarding.workplace-due', 'inapp', 'Підготуйте робоче місце: {{ newcomer_name }}', E'{{ newcomer_name }} ({{ position }}) виходить на роботу {{ start_date }}. Перевірте, чи готові робоче місце, техніка й доступи.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:onboarding.workplace-due:email')::uuid, 'onboarding.workplace-due', 'email', 'Підготуйте робоче місце: {{ newcomer_name }}', E'{{ newcomer_name }} ({{ position }}) виходить на роботу {{ start_date }}. Перевірте, чи готові робоче місце, техніка й доступи.\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("delete from notify.template where code = 'onboarding.workplace-due';");
        }
    }
}
