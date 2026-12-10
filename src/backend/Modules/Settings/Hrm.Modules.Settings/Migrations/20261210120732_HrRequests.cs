using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class HrRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:hr-requests')::uuid, 'hr-requests', '—', 'Запити керівника до HR', 'Вмикає модуль запитів: чернетки, надсилання, погодження, виконання, коментарі й файли, вхідні дії, повідомлення й джоби hr-requests-sync та hr-requests-daily. Вимкнено — ендпоінти повертають 404, джоби нічого не роблять.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:hr-requests.pay')::uuid, 'hr-requests.pay', '—', 'Запити про оклад, надбавку й переведення', 'Вмикає види запитів з грошовими умовами: переведення, зміна окладу, надбавка. Вимкнено — ці види не пропонуються й не створюються.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:hr-requests.dismissal')::uuid, 'hr-requests.dismissal', '—', 'Запит на звільнення', 'Вмикає вид «Звільнення»: після погодження запит створює справу звільнення в Onboarding. Потребує тоглів onboarding і offboarding. Вимкнено — вид не пропонується.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:processes.bpms')::uuid, 'processes.bpms', '—', 'Погодження в AI BPMS', 'Вмикає запуск процесів у AI BPMS для ключів із Settings processes.bpms-keys і джобу processes-sync. Вимкнено (або клієнта немає) — усі процеси погоджуються вручну в HRM.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:processes.bpms-keys')::uuid, 'processes.bpms-keys', '', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:processes.bpms-alert-after')::uuid, 'processes.bpms-alert-after', '5', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:processes.retention-days')::uuid, 'processes.retention-days', '1095', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:hr-requests.backdate-days')::uuid, 'hr-requests.backdate-days', '30', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:hr-requests.fulfil-days')::uuid, 'hr-requests.fulfil-days', '5', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:hr-requests.draft-retention-days')::uuid, 'hr-requests.draft-retention-days', '30', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:hr-requests.retention-days')::uuid, 'hr-requests.retention-days', '1095', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:hr-requests.max-files')::uuid, 'hr-requests.max-files', '10', now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

        }
    }
}
