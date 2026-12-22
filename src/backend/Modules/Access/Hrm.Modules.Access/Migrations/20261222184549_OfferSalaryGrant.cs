using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Access.Migrations
{
    /// <inheritdoc />
    public partial class OfferSalaryGrant : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Q-340, варіант «б»: C&B вносить у чернетку оферу лише оклад (разом з org.salary.read на підрозділ). HR-адміністратор вносить його, як і раніше,
            // через recruiting.offer.write. Інших ролей не розширюємо.
            migrationBuilder.Sql(@"insert into access.role_permission (role_id, permission_code)
select r.id, 'recruiting.offer.salary' from access.role r where r.code = 'cnb'
on conflict do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from access.role_permission rp using access.role r
where rp.role_id = r.id and r.code = 'cnb' and rp.permission_code = 'recruiting.offer.salary';");
        }
    }
}
