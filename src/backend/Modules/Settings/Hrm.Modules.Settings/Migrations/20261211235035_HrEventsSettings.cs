using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class HrEventsSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Кадрові події, PR 1 (TDD hr-events-orders, ADR-0025): тогл вимкнено (Local вмикає LocalSeeder); налаштування — «припущення — підтвердити» (Q-205).
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:hr-events')::uuid, 'hr-events', '—', 'Кадрові події', 'Вмикає журнал кадрових подій (прийом, переведення, зміна окладу, звільнення) з кроками обробки наказу «дані → 1С → DocNet → копія 1С»: ендпоінти /hr-events, ручні події, позначки кроків, вхідні дії, повідомлення й джобу hr-events-daily. Вимкнено — ендпоінти повертають 404, джоба нічого не робить, запити й справи працюють як раніше.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:hr-events.sla-days')::uuid, 'hr-events.sla-days', '{""prepare"":2,""onec"":3,""docnet"":3,""confirm"":14}', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:hr-events.lead-days')::uuid, 'hr-events.lead-days', '{""prepare"":5,""onec"":3,""docnet"":1}', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:hr-events.docnet-kinds')::uuid, 'hr-events.docnet-kinds', '[""hire"",""transfer"",""salary_change"",""dismissal""]', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:hr-events.confirm-kinds')::uuid, 'hr-events.confirm-kinds', '[""hire"",""transfer"",""dismissal""]', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:hr-events.batch-max')::uuid, 'hr-events.batch-max', '200', now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.setting where key in ('hr-events.sla-days', 'hr-events.lead-days', 'hr-events.docnet-kinds', 'hr-events.confirm-kinds', 'hr-events.batch-max');");
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key = 'hr-events';");
        }
    }
}
