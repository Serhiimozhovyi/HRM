using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class StageSettingsToggle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:recruiting.stage-settings')::uuid, 'recruiting.stage-settings', 'БВ-10', 'Налаштування етапів воронки', 'Сторінка, де HR-адміністратор змінює назви, строки, листи й порядок етапів, додає власні етапи та вимикає зайві.', true, now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key = 'recruiting.stage-settings';");

        }
    }
}
