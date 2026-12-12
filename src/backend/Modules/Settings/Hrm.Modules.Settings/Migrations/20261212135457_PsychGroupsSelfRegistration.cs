using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class PsychGroupsSelfRegistration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Психологія, зріз 3, PR 3 (TDD group-events): тогл самозапису на заходи вимкнено (Local вмикає LocalSeeder).
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:psych.groups.self-registration')::uuid, 'psych.groups.self-registration', '—', 'Самозапис працівників на групові заходи', 'Працівник бачить анонсовані заходи своєї аудиторії з вільними місцями, реєструється зі згодою й скасовує участь; заходи — у «Моїх записах» (ADR-0026). Вимкнено — ендпоінти /api/v1/psych/my/groups відповідають 404, учасників додає лише психолог.', false, now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key = 'psych.groups.self-registration';");
        }
    }
}
