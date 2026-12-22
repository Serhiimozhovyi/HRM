using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class MilitaryNoticeTitle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Те саме сповіщення тепер іде і про відстрочку, а не лише про бронювання.
            migrationBuilder.Sql(@"update notify.template set subject = 'Військовий облік: спливає строк' where code = 'hr-military.task' and subject = 'Строк бронювання: потрібна дія';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"update notify.template set subject = 'Строк бронювання: потрібна дія' where code = 'hr-military.task' and subject = 'Військовий облік: спливає строк';");
        }
    }
}
