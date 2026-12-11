using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class CandidateAssessments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Психологія, зріз 2, PR 1 (TDD candidate-assessments): тогл карток кандидатів вимкнено (Local вмикає LocalSeeder), налаштування — як у коді.
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:psych.assessments')::uuid, 'psych.assessments', '—', 'Психодіагностика й співбесіди кандидатів', 'Черга кандидатів на етапі «Перевірка психолога» і картки психодіагностики та співбесід з висновком (потребує psych). Вимкнено — ендпоінти /api/v1/psych/assessments відповідають 404, нових карток немає. Вмикати після відповідей на Q-195, Q-196 і Q-197.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:psych.candidate-consent-version')::uuid, 'psych.candidate-consent-version', '1', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:psych.assessments.queue-max')::uuid, 'psych.assessments.queue-max', '200', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:psych.assessments.draft-retention-days')::uuid, 'psych.assessments.draft-retention-days', '90', now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.setting where key in ('psych.candidate-consent-version', 'psych.assessments.queue-max', 'psych.assessments.draft-retention-days');");
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key = 'psych.assessments';");
        }
    }
}
