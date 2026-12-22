using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class TemplateProposalsToggle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:onboarding.template-proposals')::uuid, 'onboarding.template-proposals', 'Q-370', 'Пропозиції керівників до шаблонів адаптації', 'Керівник пропонує зміни до плану адаптації для посад свого підрозділу, кадровик затверджує або відхиляє. Вимкнено — пропозицій немає, шаблони змінює лише кадровик.', false, now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key = 'onboarding.template-proposals';");
        }
    }
}
