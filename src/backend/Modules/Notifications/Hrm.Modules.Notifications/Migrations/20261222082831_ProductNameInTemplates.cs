using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class ProductNameInTemplates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Робочу назву «Talent OS» замінено на «HRM AgriChain» (рішення Сергія, 2026-12-09); змінені адміністратором тексти лишаються, міняється лише назва.
            migrationBuilder.Sql(@"update notify.template set subject = replace(subject, 'Talent OS', 'HRM AgriChain'), body = replace(body, 'Talent OS', 'HRM AgriChain') where subject like '%Talent OS%' or body like '%Talent OS%';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"update notify.template set subject = replace(subject, 'HRM AgriChain', 'Talent OS'), body = replace(body, 'HRM AgriChain', 'Talent OS') where subject like '%HRM AgriChain%' or body like '%HRM AgriChain%';");
        }
    }
}
