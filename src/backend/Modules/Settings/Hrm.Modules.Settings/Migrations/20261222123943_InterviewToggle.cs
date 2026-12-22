using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class InterviewToggle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Співбесіди (БВ-14): увімкнено одразу; листи кандидату лишаються за окремим тоглом recruiting.letters.
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:recruiting.interviews')::uuid, 'recruiting.interviews', '—', 'Співбесіди', 'Планування співбесід: вільні слоти, перенесення, скасування, файл календаря, запрошення й нагадування.', true, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:recruiting.interview-day-start')::uuid, 'recruiting.interview-day-start', '9', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:recruiting.interview-day-end')::uuid, 'recruiting.interview-day-end', '18', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:recruiting.interview-reminder-hours')::uuid, 'recruiting.interview-reminder-hours', '24', now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.setting where key like 'recruiting.interview-%';");
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key = 'recruiting.interviews';");
        }
    }
}
