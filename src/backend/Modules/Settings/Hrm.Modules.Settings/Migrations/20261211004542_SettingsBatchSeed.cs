using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class SettingsBatchSeed : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:settings.batch')::uuid, 'settings.batch', '—', 'Атомарне збереження налаштувань', 'Вмикає POST /settings/batch: кілька тоглів і налаштувань одним запитом, усе або нічого, з версіями. Увімкнено за замовчуванням. Вимкнено — ендпоінт повертає 404, а окремі тогли, як і раніше, змінює PUT /settings/toggles/{key}.', true, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:offboarding.remind-cooldown-hours')::uuid, 'offboarding.remind-cooldown-hours', '4', now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("delete from settings.feature_toggle where key = 'settings.batch';");
            migrationBuilder.Sql("delete from settings.setting where key = 'offboarding.remind-cooldown-hours';");
        }
    }
}
