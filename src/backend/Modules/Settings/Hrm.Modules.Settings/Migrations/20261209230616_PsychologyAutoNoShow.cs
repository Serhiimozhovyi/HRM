using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class PsychologyAutoNoShow : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Через скільки днів після початку запис, що лишився «booked» без картки, стає «не прийшов» і йде під ретенцію Psychology.
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:psych.booking.auto-no-show-days')::uuid, 'psych.booking.auto-no-show-days', '7', now()) on conflict (key) do nothing;");

        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("delete from settings.setting where key = 'psych.booking.auto-no-show-days';");

        }
    }
}
