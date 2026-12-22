using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class OutlookToggle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:recruiting.outlook')::uuid, 'recruiting.outlook', 'БВ-14', 'Співбесіди в Outlook', 'Вільні слоти враховують зайнятість учасників в Outlook, а призначена співбесіда стає зустріччю в календарі з посиланням Teams. Вимкнено до доступу до Microsoft 365 (Q-361).', false, now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key = 'recruiting.outlook';");
        }
    }
}
