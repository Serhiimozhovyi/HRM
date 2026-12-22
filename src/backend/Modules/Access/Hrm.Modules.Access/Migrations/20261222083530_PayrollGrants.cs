using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Access.Migrations
{
    /// <inheritdoc />
    public partial class PayrollGrants : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Контроль ФОП (БВ-9, TDD payroll-control, «Права», припущення — підтвердити): завантажує й веде звіт C&B; роль «Фінанси» (стейкхолдер БВ-9
            // «ФОП бюджет/факт») бачить контроль і опубліковані звіти. HR Admin, HRBP і керівники ФОП не бачать, доки цього не вирішено.
            migrationBuilder.Sql(@"insert into access.role (id, code, name, is_system, created_at) values (md5('access.role:finance')::uuid, 'finance', 'Фінанси', true, now()) on conflict (code) do nothing;");
            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code)
select r.id, g.code from access.role r
join (values
('cnb', 'comp.payroll.import'),
('cnb', 'comp.payroll.read'),
('cnb', 'comp.payroll.review'),
('finance', 'access.me.read'),
('finance', 'comp.payroll.read')
) as g(role, code) on g.role = r.code
on conflict do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Роль лишається, якщо її вже комусь призначено: разом з нею зникли б призначення.
            migrationBuilder.Sql(@"delete from access.role_permission rp
using access.role r, (values
('cnb', 'comp.payroll.import'),
('cnb', 'comp.payroll.read'),
('cnb', 'comp.payroll.review'),
('finance', 'access.me.read'),
('finance', 'comp.payroll.read')
) as g(role, code)
where rp.role_id = r.id and r.code = g.role and rp.permission_code = g.code;");
        }
    }
}
