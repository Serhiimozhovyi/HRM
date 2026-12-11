using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class VeteransMonitoring : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Ветеранський напрям, PR 3 (TDD veterans-support): тогли моніторингу, розсилки й Telegram-бота вимкнено (у Local перші два вмикає LocalSeeder; бот — ніколи автоматично).
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:veterans.monitoring')::uuid, 'veterans.monitoring', '—', 'AI-моніторинг офіційних джерел', 'Джоба veterans-monitoring і ручний запуск: AI-задача veterans.monitoring через AI Tasks і MCP готує чернетки дописів. Потребує veterans і ai.tasks. Персональних даних у вході немає.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:veterans.distribution')::uuid, 'veterans.distribution', '—', 'Розсилка дописів ветеранам', 'Канали email і в застосунку для погоджених дописів: адресати — активні картки з підпискою й категорією аудиторії. Потребує veterans.support (з висновком юриста).', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:veterans.telegram-bot')::uuid, 'veterans.telegram-bot', '—', 'Telegram-бот (заглушка)', 'Бот не погоджено, викликів Telegram API немає. Лише Local і Testing з Veterans:Telegram:Adapter = stub; поза ними — 409 veterans_telegram_bot_unavailable.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:veterans.monitoring-time')::uuid, 'veterans.monitoring-time', '07:00', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:veterans.monitoring.max-items')::uuid, 'veterans.monitoring.max-items', '30', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:veterans.monitoring.known-urls-max')::uuid, 'veterans.monitoring.known-urls-max', '2000', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:veterans.dedupe-days')::uuid, 'veterans.dedupe-days', '365', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:ai.deadline-minutes.veterans.monitoring')::uuid, 'ai.deadline-minutes.veterans.monitoring', '120', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:veterans.distribution-max-recipients')::uuid, 'veterans.distribution-max-recipients', '1000', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:veterans.rejected-post-retention-days')::uuid, 'veterans.rejected-post-retention-days', '180', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:veterans.post-retention-days')::uuid, 'veterans.post-retention-days', '1095', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:veterans.monitoring.max-active-sources')::uuid, 'veterans.monitoring.max-active-sources', '50', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:veterans.post-mail-retention-days')::uuid, 'veterans.post-mail-retention-days', '30', now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key in ('veterans.monitoring','veterans.distribution','veterans.telegram-bot');");
            migrationBuilder.Sql(@"delete from settings.setting where key in ('veterans.monitoring-time','veterans.monitoring.max-items','veterans.monitoring.known-urls-max','veterans.dedupe-days','ai.deadline-minutes.veterans.monitoring','veterans.distribution-max-recipients','veterans.rejected-post-retention-days','veterans.post-retention-days','veterans.monitoring.max-active-sources','veterans.post-mail-retention-days');");
        }
    }
}
