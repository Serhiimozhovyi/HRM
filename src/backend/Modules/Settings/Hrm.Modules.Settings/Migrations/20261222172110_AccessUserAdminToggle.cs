using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class AccessUserAdminToggle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:access.user-admin')::uuid, 'access.user-admin', 'БВ-22', 'Користувачі й ролі', 'Адміністратор шукає користувачів, призначає й знімає ролі у межах своєї області.', true, now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key = 'access.user-admin';");
        }
    }
}
