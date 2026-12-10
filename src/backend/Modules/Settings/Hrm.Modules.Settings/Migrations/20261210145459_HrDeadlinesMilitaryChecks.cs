using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class HrDeadlinesMilitaryChecks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:hr-deadlines')::uuid, 'hr-deadlines', '—', 'Кадрові строки', 'Вмикає строки трудових відносин (договір, випробувальний термін, строкові умови, декрет): фазу джоби hr-deadlines-daily, задачі кадровику, повідомлення кадровику й керівнику, вхідні дії та екран «Строки і контроль даних». Вимкнено — ендпоінти повертають 404, джоба нічого не робить.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:hr-data-check')::uuid, 'hr-data-check', '—', 'Нічна перевірка даних', 'Вмикає нічну перевірку даних 1С (джоба hr-data-check-nightly), задачі за знахідками, ранковий дайджест, вхідні дії й запуск «Перевірити зараз». Вимкнено — перевірка не працює, ендпоінти повертають 404.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:hr-military')::uuid, 'hr-military', '—', 'Військовий облік', 'Вмикає реєстр військового обліку, імпорт файлу, строки бронювання, облікові події, задачі військово-облікового столу й ендпоінти /military. Поза Local, CI і Testing вмикається лише з висновком юриста (HrAdmin:Military:Approval). Вимкнено — ендпоінти повертають 404, вхідні порожні.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:hr-military.sync')::uuid, 'hr-military.sync', '—', 'Синхронізація військового обліку', 'Вмикає джобу hr-military-sync: знімок військового обліку через адаптер з конфігурації (stub у Local, CI і Testing). Потребує тоглу hr-military. Вимкнено — джоба нічого не робить, лишається ручний імпорт файлу.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:hr-military.manager-notice')::uuid, 'hr-military.manager-notice', '—', 'Повідомлення керівнику про бронювання', 'Вмикає повідомлення керівнику за 14 днів до кінця строку бронювання й картку повідомлення (лише ПІБ, посада, підрозділ і дата). Потребує тоглу hr-military. Вимкнено — керівник нічого не отримує, ланцюжок для військово-облікового столу триває.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:hr-deadlines.thresholds')::uuid, 'hr-deadlines.thresholds', '30,14,7', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:hr-deadlines.disabled-kinds')::uuid, 'hr-deadlines.disabled-kinds', '', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:hr-military.reservation-steps')::uuid, 'hr-military.reservation-steps', '60:task,30:repeat,14:manager,7:lead,0:expired', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:hr-military.event-lookback-days')::uuid, 'hr-military.event-lookback-days', '30', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:hr-data-check.max-fte')::uuid, 'hr-data-check.max-fte', '1.0', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:hr-data-check.disabled-rules')::uuid, 'hr-data-check.disabled-rules', '', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:hr-data-check.return-lookback-days')::uuid, 'hr-data-check.return-lookback-days', '30', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:hr-data-check.reservation-grace-days')::uuid, 'hr-data-check.reservation-grace-days', '3', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:hr-data-check.fix-days')::uuid, 'hr-data-check.fix-days', '5', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:hr-military.delete-max-rows')::uuid, 'hr-military.delete-max-rows', '50', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:hr-military.delete-max-percent')::uuid, 'hr-military.delete-max-percent', '10', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:hr-control.task-retention-days')::uuid, 'hr-control.task-retention-days', '1095', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:hr-control.deadline-retention-days')::uuid, 'hr-control.deadline-retention-days', '400', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:hr-control.run-retention-days')::uuid, 'hr-control.run-retention-days', '90', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:hr-military.retention-days-after-exit')::uuid, 'hr-military.retention-days-after-exit', '90', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:hr-military.change-retention-days')::uuid, 'hr-military.change-retention-days', '1095', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:hr-military.import-retention-days')::uuid, 'hr-military.import-retention-days', '365', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:org.term-delete-max-rows')::uuid, 'org.term-delete-max-rows', '200', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:org.term-delete-max-percent')::uuid, 'org.term-delete-max-percent', '20', now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

        }
    }
}
