using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Access.Migrations
{
    /// <inheritdoc />
    public partial class EngagementGrants : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // БВ-5 кабінету й БВ-8 адаптації (ADR-0040, ADR-0041): робочі рішення Claude, підтвердити (Q-390…Q-397). Опитування веде кадровик; звернення «маю намір
            // звільнитися» читає лише HRBP: ні керівник, ні кадровик його не бачать.
            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code)
select r.id, g.code from access.role r
join (values
('hiring_manager', 'engagement.result.read'),
('hiring_manager', 'engagement.plan.manage'),
('hiring_manager', 'engagement.kpi.manage'),
('hiring_manager', 'engagement.agenda.own'),
('hrbp', 'engagement.result.read'),
('hrbp', 'engagement.plan.manage'),
('hrbp', 'engagement.kpi.manage'),
('hrbp', 'engagement.agenda.own'),
('hr_admin', 'engagement.result.read'),
('hr_admin', 'engagement.plan.manage'),
('hr_admin', 'engagement.kpi.manage'),
('hr_admin', 'engagement.agenda.own'),
('hr_admin', 'engagement.survey.manage'),
('hrbp', 'offboarding.intent.read')
) as g(role, code) on g.role = r.code
on conflict do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from access.role_permission rp
using access.role r, (values
('hiring_manager', 'engagement.result.read'),
('hiring_manager', 'engagement.plan.manage'),
('hiring_manager', 'engagement.kpi.manage'),
('hiring_manager', 'engagement.agenda.own'),
('hrbp', 'engagement.result.read'),
('hrbp', 'engagement.plan.manage'),
('hrbp', 'engagement.kpi.manage'),
('hrbp', 'engagement.agenda.own'),
('hr_admin', 'engagement.result.read'),
('hr_admin', 'engagement.plan.manage'),
('hr_admin', 'engagement.kpi.manage'),
('hr_admin', 'engagement.agenda.own'),
('hr_admin', 'engagement.survey.manage'),
('hrbp', 'offboarding.intent.read')
) as g(role, code)
where rp.role_id = r.id and r.code = g.role and rp.permission_code = g.code;");
        }
    }
}
