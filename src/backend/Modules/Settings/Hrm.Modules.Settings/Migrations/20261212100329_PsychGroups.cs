using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class PsychGroups : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Психологія, зріз 3, PR 1 (TDD group-sessions): групові заняття служби — вимкнено (Local вмикає LocalSeeder). У PredProd/Prod не вмикати до PR 2.
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:psych.groups')::uuid, 'psych.groups', '—', 'Групові заняття служби (сеанси БСТ, тренінги, вебінари)', 'Заняття в робочому просторі психолога: створення, публікація, скасування, учасники від психолога (потребує psych). Вимкнено — ендпоінти /api/v1/psych/groups відповідають 404. У PredProd/Prod не вмикати до PR 2 зрізу 3 (виправлення ретенції клієнтів) і до погодження видів занять (Q-211, Q-213).', false, now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key = 'psych.groups';");
        }
    }
}
