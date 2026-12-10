using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Access.Migrations
{
    /// <inheritdoc />
    public partial class LearningAdmin : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Розвиток персоналу, зріз 1 (TDD learning-assignments): нова роль без користувачів і гранти development.* (припущення, Q-100, Q-102).
            // hr_admin призначень не веде: навчання — зона відділу розвитку.
            migrationBuilder.Sql(@"insert into access.role (id, code, name, is_system, created_at) values (md5('access.role:learning_admin')::uuid, 'learning_admin', 'Адміністратор навчання', true, now()) on conflict (code) do nothing;");
            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code)
select r.id, g.code from access.role r
join (values
('employee', 'development.learning.self'),
('employee', 'development.catalog.read'),
('hiring_manager', 'development.catalog.read'),
('hrbp', 'development.catalog.read'),
('hr_admin', 'development.catalog.read'),
('learning_admin', 'development.catalog.read'),
('hiring_manager', 'development.team.read'),
('hrbp', 'development.team.read'),
('learning_admin', 'development.team.read'),
('hiring_manager', 'development.assign.team'),
('hrbp', 'development.assign.team'),
('learning_admin', 'development.catalog.manage'),
('learning_admin', 'development.assignment.manage'),
('learning_admin', 'development.completion.record'),
('learning_admin', 'development.request.handle'),
('learning_admin', 'development.lms.import'),
('learning_admin', 'access.me.read'),
('learning_admin', 'notifications.read'),
('learning_admin', 'org.department.read')
) as g(role, code) on g.role = r.code
on conflict do nothing;");

        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from access.role_permission where permission_code like 'development.%';");
            migrationBuilder.Sql(@"delete from access.role_assignment where role_id in (select id from access.role where code = 'learning_admin'); delete from access.role_permission where role_id in (select id from access.role where code = 'learning_admin'); delete from access.role where code = 'learning_admin';");

        }
    }
}
