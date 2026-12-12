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
            // Психологія, зріз 3, PR 1 (TDD group-events): тогл заходів вимкнено (Local вмикає LocalSeeder), налаштування — як у коді.
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:psych.groups')::uuid, 'psych.groups', '—', 'Групові заходи психологічної служби', 'Розділ «Заходи» кабінету психолога: групові сеанси БСТ, тренінги, вебінари, лекції, групи підтримки — картки, анонс, скасування, учасники зі згодою (ADR-0026). Вимкнено — ендпоінти /api/v1/psych/groups відповідають 404.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:psych.groups.max-capacity')::uuid, 'psych.groups.max-capacity', '200', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:psych.groups.offer-hours')::uuid, 'psych.groups.offer-hours', '24', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:psych.groups.cancel-min-hours')::uuid, 'psych.groups.cancel-min-hours', '2', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:psych.groups.feedback-days')::uuid, 'psych.groups.feedback-days', '7', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:psych.groups.feedback-comments-min')::uuid, 'psych.groups.feedback-comments-min', '8', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:psych.groups.retention-years')::uuid, 'psych.groups.retention-years', '3', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:psych.groups.draft-retention-days')::uuid, 'psych.groups.draft-retention-days', '90', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:psych.groups.cancel-spread-minutes')::uuid, 'psych.groups.cancel-spread-minutes', '10', now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.setting where key in ('psych.groups.max-capacity', 'psych.groups.offer-hours', 'psych.groups.cancel-min-hours', 'psych.groups.feedback-days', 'psych.groups.feedback-comments-min', 'psych.groups.retention-years', 'psych.groups.draft-retention-days', 'psych.groups.cancel-spread-minutes');");
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key = 'psych.groups';");
        }
    }
}
