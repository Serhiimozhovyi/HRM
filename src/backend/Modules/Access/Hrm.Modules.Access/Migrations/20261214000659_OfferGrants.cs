using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Access.Migrations
{
    /// <inheritdoc />
    public partial class OfferGrants : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Офер кандидату (TDD offer-approval, PR 1; Q-300 — рішення Сергія 2026-12-14): читають рекрутер, кадровик, керівник найму
            // (лише свої вакансії), HRBP, C&B; чернетку пишуть рекрутер і кадровик; погоджують керівник найму й HRBP, оклад — C&B (PR 2).
            // Суму окладу бачать лише власники org.salary.read на підрозділ вакансії.
            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code)
select r.id, g.code from access.role r
join (values
('recruiter', 'recruiting.offer.read'),
('hr_admin', 'recruiting.offer.read'),
('hiring_manager', 'recruiting.offer.read'),
('hrbp', 'recruiting.offer.read'),
('cnb', 'recruiting.offer.read'),
('recruiter', 'recruiting.offer.write'),
('hr_admin', 'recruiting.offer.write'),
('hiring_manager', 'recruiting.offer.approve'),
('hrbp', 'recruiting.offer.approve'),
('cnb', 'recruiting.offer.approve_salary')
) as g(role, code) on g.role = r.code
on conflict do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Лише видані тут гранти: права, які адміністратор видав іншим ролям уручну, лишаються.
            migrationBuilder.Sql(@"delete from access.role_permission rp
using access.role r, (values
('recruiter', 'recruiting.offer.read'),
('hr_admin', 'recruiting.offer.read'),
('hiring_manager', 'recruiting.offer.read'),
('hrbp', 'recruiting.offer.read'),
('cnb', 'recruiting.offer.read'),
('recruiter', 'recruiting.offer.write'),
('hr_admin', 'recruiting.offer.write'),
('hiring_manager', 'recruiting.offer.approve'),
('hrbp', 'recruiting.offer.approve'),
('cnb', 'recruiting.offer.approve_salary')
) as g(role, code)
where rp.role_id = r.id and r.code = g.role and rp.permission_code = g.code;");
        }
    }
}
