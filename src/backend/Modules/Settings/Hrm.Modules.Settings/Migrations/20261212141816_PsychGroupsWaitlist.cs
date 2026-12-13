using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class PsychGroupsWaitlist : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Психологія, зріз 3, PR 4 (TDD group-events): тогл листа очікування вимкнено (Local вмикає LocalSeeder).
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:psych.groups.waitlist')::uuid, 'psych.groups.waitlist', '—', 'Лист очікування на групові заходи', 'Коли місць немає, працівник записується в лист очікування; звільнене місце пропонується першому в черзі з обмеженим часом на підтвердження (psych.groups.offer-hours), прострочена пропозиція переходить до наступного (ADR-0026). Вимкнено — нових записів у чергу немає (повний захід відповідає 409 group_full), а наявна черга дообслуговується: пропозиції й далі видаються й спливають.', false, now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key = 'psych.groups.waitlist';");
        }
    }
}
