using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Access.Migrations
{
    /// <inheritdoc />
    public partial class TelegramGrants : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Канал Telegram (ADR-0042, припущення — підтвердити): код працівнику без облікового запису видають адміністратор навчання й HR Admin у своїй області;
            // сторінка «Тестовий Telegram» існує лише із заглушкою.
            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code)
select r.id, g.code from access.role r
join (values
('learning_admin', 'notifications.telegram.manage'),
('hr_admin', 'notifications.telegram.manage'),
('it_admin', 'notifications.telegram.test'),
('hr_admin', 'notifications.telegram.test')
) as g(role, code) on g.role = r.code
on conflict do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from access.role_permission rp
using access.role r, (values
('learning_admin', 'notifications.telegram.manage'),
('hr_admin', 'notifications.telegram.manage'),
('it_admin', 'notifications.telegram.test'),
('hr_admin', 'notifications.telegram.test')
) as g(role, code)
where rp.role_id = r.id and r.code = g.role and rp.permission_code = g.code;");
        }
    }
}
