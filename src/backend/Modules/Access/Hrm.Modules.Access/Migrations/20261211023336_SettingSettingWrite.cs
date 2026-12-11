using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Access.Migrations
{
    /// <inheritdoc />
    public partial class SettingSettingWrite : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Налаштування кадрової політики через POST /settings/batch (TDD ui-api-gaps, зміни після рев'ю): окремий дозвіл settings.setting.write
            // лише в hr_admin. ІТ-адміністратор (settings.toggle.write) його не отримує: порогів малих груп і нагадувань він не змінює.
            // Ідемпотентно: повторний запуск нічого не додає.
            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code)
select r.id, 'settings.setting.write' from access.role r where r.code = 'hr_admin'
on conflict do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from access.role_permission where permission_code = 'settings.setting.write';");
        }
    }
}
