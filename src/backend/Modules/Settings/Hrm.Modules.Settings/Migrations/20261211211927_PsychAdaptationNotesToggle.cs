using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class PsychAdaptationNotesToggle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Психологія, зріз 2, PR 2 (TDD candidate-assessments): рекомендації для адаптації в карті найму — вимкнено до відповіді на Q-40 (Local вмикає LocalSeeder).
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:psych.assessments.adaptation-notes')::uuid, 'psych.assessments.adaptation-notes', '—', 'Рекомендації для адаптації в карті найму', 'Рекомендації психолога для адаптації кандидата виходять у карту найму рекрутеру й керівнику разом із висновком (Q-40). Вимкнено — карта найму показує лише висновок, картка психолога — adaptationNotesShared: false. Вмикати лише після відповіді на Q-40.', false, now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key = 'psych.assessments.adaptation-notes';");
        }
    }
}
