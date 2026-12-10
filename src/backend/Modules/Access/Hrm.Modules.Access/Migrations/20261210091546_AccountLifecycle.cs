using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Access.Migrations
{
    /// <inheritdoc />
    public partial class AccountLifecycle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "deactivated_at",
                schema: "access",
                table: "user",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "deactivated_by_module",
                schema: "access",
                table: "user",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "deactivation_ref",
                schema: "access",
                table: "user",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            // Звільнення (TDD offboarding): гранти offboarding.*, виконавець пункту HRBP (exit interview) бачить «Мої задачі» й закриває пункти.
            // offboarding.interview.respond — респонденти анкети (працівник, керівник) і HRBP, який вносить відповіді.
            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code)
select r.id, g.code from access.role r
join (values
('hr_admin', 'offboarding.case.read'),
('hr_admin', 'offboarding.case.manage'),
('hr_admin', 'offboarding.reason.read'),
('hr_admin', 'offboarding.analytics.read'),
('hrbp', 'offboarding.case.read'),
('hrbp', 'offboarding.reason.read'),
('hrbp', 'offboarding.interview.read'),
('hrbp', 'offboarding.interview.respond'),
('hrbp', 'offboarding.analytics.read'),
('hrbp', 'onboarding.task.execute'),
('hrbp', 'onboarding.task.complete'),
('hiring_manager', 'offboarding.case.read'),
('hiring_manager', 'offboarding.interview.respond'),
('employee', 'offboarding.my-exit'),
('employee', 'offboarding.interview.respond')
) as g(role, code) on g.role = r.code
on conflict do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "deactivated_at",
                schema: "access",
                table: "user");

            migrationBuilder.Sql(@"delete from access.role_permission where permission_code like 'offboarding.%' or (permission_code in ('onboarding.task.execute', 'onboarding.task.complete') and role_id = (select id from access.role where code = 'hrbp'));");

            migrationBuilder.DropColumn(
                name: "deactivated_by_module",
                schema: "access",
                table: "user");

            migrationBuilder.DropColumn(
                name: "deactivation_ref",
                schema: "access",
                table: "user");
        }
    }
}
