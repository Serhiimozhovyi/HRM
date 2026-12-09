using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class SliceThreeToggles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // -- Тогли й налаштування зрізу 3 (TDD AI в рекрутингу): ідемпотентно, усі тогли вимкнено; Local вмикає Migrator.
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:ai.tasks')::uuid, 'ai.tasks', '—', 'AI-задачі для агента', 'Вмикає чергу AI-задач: /agent/v1, /mcp, ендпоінти /api/v1/ai і джоби ai-task-expiry та ai-retention. Вимкнено — вони відповідають 404, нові задачі не ставляться.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:ai.agent-webhook')::uuid, 'ai.agent-webhook', '—', 'Вебхук-підказка агентам', 'Вмикає вебхук-підказку агентам про нову задачу (без ПД і токена, підпис HMAC). Вимкнено — агенти лише опитують чергу.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:recruiting.ai.resume-parse')::uuid, 'recruiting.ai.resume-parse', '—', 'AI: розбір резюме', 'Вмикає задачу AI «розібрати резюме» (кнопка в картці кандидата). Обробляє ПД кандидата: поза Local потребує висновку юриста (AiTasks:CandidatePersonalData). Вимкнено — кнопки немає, ендпоінти 404; профіль заповнюється вручну.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:recruiting.ai.shortlist')::uuid, 'recruiting.ai.shortlist', '—', 'AI: short list', 'Вмикає задачу AI «short list» на дошці вакансії (рейтинг кандидатів із профілем). Обробляє ПД кандидатів: поза Local потребує висновку юриста. Вимкнено — кнопки немає; позначка short list ставиться вручну.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:recruiting.ai.interview-questions')::uuid, 'recruiting.ai.interview-questions', '—', 'AI: питання до інтерв''ю', 'Вмикає задачу AI «питання до інтерв''ю» за вакансією і за заявкою кандидата. Питання за вакансією ПД не містять; за заявкою — потребують висновку юриста поза Local. Вимкнено — набір питань редагується вручну.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:ai.lease-minutes')::uuid, 'ai.lease-minutes', '10', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:ai.max-attempts')::uuid, 'ai.max-attempts', '3', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:ai.shortlist.max-candidates')::uuid, 'ai.shortlist.max-candidates', '50', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:ai.result-max-bytes')::uuid, 'ai.result-max-bytes', '262144', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:ai.file-max-bytes')::uuid, 'ai.file-max-bytes', '10485760', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:ai.max-active-per-user')::uuid, 'ai.max-active-per-user', '20', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:ai.client-token-max-days')::uuid, 'ai.client-token-max-days', '90', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:ai.task-retention-days')::uuid, 'ai.task-retention-days', '90', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:ai.tool-log-retention-days')::uuid, 'ai.tool-log-retention-days', '365', now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("delete from settings.feature_toggle where key in ('ai.tasks', 'ai.agent-webhook', 'recruiting.ai.resume-parse', 'recruiting.ai.shortlist', 'recruiting.ai.interview-questions'); delete from settings.setting where key in ('ai.lease-minutes', 'ai.max-attempts', 'ai.shortlist.max-candidates', 'ai.result-max-bytes', 'ai.file-max-bytes', 'ai.max-active-per-user', 'ai.client-token-max-days', 'ai.task-retention-days', 'ai.tool-log-retention-days');");
        }
    }
}
