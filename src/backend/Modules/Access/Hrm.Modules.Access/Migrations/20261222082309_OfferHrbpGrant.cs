using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Access.Migrations
{
    /// <inheritdoc />
    public partial class OfferHrbpGrant : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Погодження оферу (TDD offer-approval, PR 2; Q-300): крок HRBP має власне право, щоб HRBP не вирішував крок керівника, а керівник — крок HRBP.
            // Виданий HRBP у PR 1 recruiting.offer.approve забираємо: HRBP створює заявки на підбір за керівника, тож як автор заявки закрив би й крок керівника.
            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code)
select r.id, 'recruiting.offer.approve_hrbp' from access.role r where r.code = 'hrbp'
on conflict do nothing;
delete from access.role_permission rp using access.role r
where rp.role_id = r.id and r.code = 'hrbp' and rp.permission_code = 'recruiting.offer.approve';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from access.role_permission rp using access.role r
where rp.role_id = r.id and r.code = 'hrbp' and rp.permission_code = 'recruiting.offer.approve_hrbp';
insert into access.role_permission (role_id, permission_code)
select r.id, 'recruiting.offer.approve' from access.role r where r.code = 'hrbp'
on conflict do nothing;");
        }
    }
}
