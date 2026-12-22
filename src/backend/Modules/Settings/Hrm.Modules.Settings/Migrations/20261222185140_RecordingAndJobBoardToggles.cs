using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class RecordingAndJobBoardToggles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:recruiting.interview-recording')::uuid, 'recruiting.interview-recording', 'БВ-12', 'Запис співбесід', 'Згода кандидата на запис, файл або запис із Teams, розшифровка й строк зберігання. Без внесеної згоди запис додати не можна. Вимкнено до відповіді юриста (Q-07).', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:recruiting.ai.interview-review')::uuid, 'recruiting.ai.interview-review', 'БВ-12', 'AI: огляд співбесіди', 'Огляд за розшифровкою без імен: що підтвердилося, що уточнити; балів і рішень немає. Потребує recruiting.interview-recording і висновку юриста про персональні дані.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:recruiting.job-boards')::uuid, 'recruiting.job-boards', 'БВ-6', 'Автопублікація вакансій', 'HRM публікує вакансію на підключених сайтах, оновлює стан оголошень і знімає їх після закриття вакансії. Вимкнено до корпоративних доступів (Q-19).', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:recruiting.recording-retention-days')::uuid, 'recruiting.recording-retention-days', '90', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:recruiting.job-boards.auto-sites')::uuid, 'recruiting.job-boards.auto-sites', '', now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key in ('recruiting.interview-recording', 'recruiting.ai.interview-review', 'recruiting.job-boards');");
            migrationBuilder.Sql(@"delete from settings.setting where key in ('recruiting.recording-retention-days', 'recruiting.job-boards.auto-sites');");
        }
    }
}
