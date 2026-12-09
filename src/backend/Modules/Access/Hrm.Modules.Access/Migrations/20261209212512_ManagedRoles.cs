using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Access.Migrations
{
    /// <inheritdoc />
    public partial class ManagedRoles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "managed_by",
                schema: "access",
                table: "role",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            // Ролі психологічної служби закріплені за модулем Psychology (managed_by): адміністратор їх не призначає й не редагує.
            // Ізольовані дозволи psych.* належать лише цим ролям, окрім psych.booking.self (employee) і psych.stats.read (hrbp, hr_admin).
            // Роль psychologist існувала й раніше, і адміністратор міг призначити її через Access. Такі призначення зроблено не потоком
            // головного психолога (IModuleRoleAssignments), тож вони знімаються, поки роль ще не закріплена за модулем (один раз).
            // Доступу вони й так не давали (другий замок — рядок psych.staff), але дозвіл psych.workspace у токені не має лишатися.
            migrationBuilder.Sql(@"delete from access.role_assignment where role_id in (select id from access.role where code = 'psychologist' and managed_by is null);");
            migrationBuilder.Sql(@"update access.role set managed_by = 'Psychology' where code = 'psychologist';");
            migrationBuilder.Sql(@"insert into access.role (id, code, name, is_system, managed_by, created_at) values (md5('access.role:psych_lead')::uuid, 'psych_lead', 'Головний психолог', true, 'Psychology', now()) on conflict (code) do nothing;");
            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code)
select r.id, g.code from access.role r
join (values
('psychologist', 'access.me.read'),
('psychologist', 'notifications.read'),
('psychologist', 'psych.workspace'),
('psych_lead', 'access.me.read'),
('psych_lead', 'notifications.read'),
('psych_lead', 'psych.workspace'),
('psych_lead', 'psych.staff.manage'),
('employee', 'psych.booking.self'),
('hrbp', 'psych.stats.read'),
('hr_admin', 'psych.stats.read')
) as g(role, code) on g.role = r.code
on conflict do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from access.role_permission where permission_code in ('psych.workspace', 'psych.staff.manage', 'psych.booking.self', 'psych.stats.read');");
            migrationBuilder.Sql(@"delete from access.role_assignment where role_id in (select id from access.role where code = 'psych_lead'); delete from access.role where code = 'psych_lead';");
            migrationBuilder.DropColumn(
                name: "managed_by",
                schema: "access",
                table: "role");
        }
    }
}
