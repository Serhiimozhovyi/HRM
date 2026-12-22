using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class OnboardingWorkplaceReminder : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:onboarding.workplace-reminder')::uuid, 'onboarding.workplace-reminder', '—', 'Нагадування керівнику про робоче місце новачка', 'Керівник отримує нагадування підготувати робоче місце за кілька днів до виходу новачка (Settings onboarding.workplace-remind-days). Працює разом із нагадуваннями адаптації. Якщо вимкнено, цього нагадування немає.', true, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:onboarding.workplace-remind-days')::uuid, 'onboarding.workplace-remind-days', '3', now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("delete from settings.setting where key = 'onboarding.workplace-remind-days';");
            migrationBuilder.Sql("delete from settings.feature_toggle where key = 'onboarding.workplace-reminder';");
        }
    }
}
