using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class OnboardingAutomationExclusionToggle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:onboarding.automation-exclusion')::uuid, 'onboarding.automation-exclusion', '—', 'Виключення новачка з автоматизації', 'Кадровик може виключити новачка з автоматизації навчання й адаптації із зазначенням причини: нагадування йому й автопризначення курсів зупиняються, пункти плану лишаються. Якщо вимкнено, дії немає, а наявні виключення не діють.', true, now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("delete from settings.feature_toggle where key = 'onboarding.automation-exclusion';");
        }
    }
}
