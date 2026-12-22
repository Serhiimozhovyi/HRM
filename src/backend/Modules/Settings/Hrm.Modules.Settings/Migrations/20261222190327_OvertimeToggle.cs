using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class OvertimeToggle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Табель понаднормових (Q-325): вимкнено, доки HR не підтвердить файл і пороги; пороги — припущення.
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:org.overtime')::uuid, 'org.overtime', '—', 'Понаднормові з табеля', 'Дозволяє завантажувати файл табеля з годинами понад норму й показує їх лише узагальнено: у HR-метриках і як ознаку вигорання в ризиках керівника. Вимкнено — показників немає (Q-325).', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:manager-cabinet.risk.overtime-hours')::uuid, 'manager-cabinet.risk.overtime-hours', '20', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:manager-cabinet.risk.overtime-people-pct')::uuid, 'manager-cabinet.risk.overtime-people-pct', '20', now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.setting where key in ('manager-cabinet.risk.overtime-hours', 'manager-cabinet.risk.overtime-people-pct');");
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key = 'org.overtime';");
        }
    }
}
