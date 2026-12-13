using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Access.Migrations
{
    /// <inheritdoc />
    public partial class DevelopmentEventsGrants : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Розвиток персоналу, зріз 3 (ТЗ 8): права за TDD mandatory-training-cycle; інструктаж — право в ролі керівника (Q-292, рішення Сергія 2026-12-14).
            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code)
select r.id, g.code from access.role r
join (values
('learning_admin', 'development.events.read'),
('hiring_manager', 'development.events.read'),
('hrbp', 'development.events.read'),
('hr_admin', 'development.events.read'),
('learning_admin', 'development.events.manage'),
('learning_admin', 'development.events.fact'),
('hiring_manager', 'development.events.fact'),
('learning_admin', 'development.events.report'),
('hrbp', 'development.events.report'),
('hr_admin', 'development.events.report'),
('hiring_manager', 'development.briefing.record')
) as g(role, code) on g.role = r.code
on conflict do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Лише видані тут гранти: права, які адміністратор видав іншим ролям уручну, лишаються.
            migrationBuilder.Sql(@"delete from access.role_permission rp
using access.role r, (values
('learning_admin', 'development.events.read'),
('hiring_manager', 'development.events.read'),
('hrbp', 'development.events.read'),
('hr_admin', 'development.events.read'),
('learning_admin', 'development.events.manage'),
('learning_admin', 'development.events.fact'),
('hiring_manager', 'development.events.fact'),
('learning_admin', 'development.events.report'),
('hrbp', 'development.events.report'),
('hr_admin', 'development.events.report'),
('hiring_manager', 'development.briefing.record')
) as g(role, code)
where rp.role_id = r.id and r.code = g.role and rp.permission_code = g.code;");
        }
    }
}
