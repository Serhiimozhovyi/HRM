using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class ManagerCabinetToggles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:manager-cabinet')::uuid, 'manager-cabinet', '—', 'Кабінет керівника', 'Вмикає кабінет керівника: головну з плитками, команду, вакансії, новачків і вхідні дії (/api/v1/manager). Вимкнено — ендпоінти повертають 404, сторінок і пункту меню немає.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:manager-cabinet.turnover')::uuid, 'manager-cabinet.turnover', '—', 'Кабінет керівника: плинність', 'Показує плинність за 12 місяців і ранню плинність на головній кабінету. Вимкнено до відповіді на Q-53 (чи містить вивантаження звільнених за 12–18 місяців): без цього цифра буде нулем або неправдою.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:manager-cabinet.closing-months')::uuid, 'manager-cabinet.closing-months', '12', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:manager-cabinet.turnover-months')::uuid, 'manager-cabinet.turnover-months', '12', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:manager-cabinet.early-leave-days')::uuid, 'manager-cabinet.early-leave-days', '183', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:manager-cabinet.understaffed-threshold-pct')::uuid, 'manager-cabinet.understaffed-threshold-pct', '85', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:manager-cabinet.inbox-max-per-source')::uuid, 'manager-cabinet.inbox-max-per-source', '100', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:recruiting.requisition-approval-days')::uuid, 'recruiting.requisition-approval-days', '2', now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key in ('manager-cabinet', 'manager-cabinet.turnover'); delete from settings.setting where key like 'manager-cabinet.%' or key = 'recruiting.requisition-approval-days';");
        }
    }
}
