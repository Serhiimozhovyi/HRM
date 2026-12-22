using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class ManagerRisks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // HR-ризики кабінету керівника (БВ-7): увімкнено одразу, видно лише тим, хто вже має кабінет; пороги — припущення (Q-366).
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:manager-cabinet.risks')::uuid, 'manager-cabinet.risks', '—', 'Кабінет керівника: HR-ризики', 'Показує підрозділи з ризиком масової плинності, постійного недоукомплектування й вигорання та числа за кожним висновком. Плинність і укомплектованість беруться зі звітів, відпустки й лікарняні — з відсутностей 1С. Людей поіменно немає, малі групи приховано. Вимкнено — вкладки немає.', true, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:manager-cabinet.risk.turnover-pct')::uuid, 'manager-cabinet.risk.turnover-pct', '25', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:manager-cabinet.risk.turnover-recent-pct')::uuid, 'manager-cabinet.risk.turnover-recent-pct', '10', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:manager-cabinet.risk.turnover-min-exits')::uuid, 'manager-cabinet.risk.turnover-min-exits', '3', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:manager-cabinet.risk.understaffed-months')::uuid, 'manager-cabinet.risk.understaffed-months', '3', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:manager-cabinet.risk.vacation-people-pct')::uuid, 'manager-cabinet.risk.vacation-people-pct', '30', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:manager-cabinet.risk.sick-leaves')::uuid, 'manager-cabinet.risk.sick-leaves', '3', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:manager-cabinet.risk.sick-people-pct')::uuid, 'manager-cabinet.risk.sick-people-pct', '20', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:manager-cabinet.risk.vacant-pct')::uuid, 'manager-cabinet.risk.vacant-pct', '20', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:manager-cabinet.risk.burnout-min-signals')::uuid, 'manager-cabinet.risk.burnout-min-signals', '2', now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.setting where key like 'manager-cabinet.risk.%';");
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key = 'manager-cabinet.risks';");
        }
    }
}
