using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class PersonalDataReminderToggle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:hr-personal-data-reminder')::uuid, 'hr-personal-data-reminder', '—', 'Нагадування про зміну облікових даних', 'Раз на добу (джоба hr-deadlines-daily) нагадує працівникам повідомляти кадрову службу про зміну прізвища, адреси, сімейного стану й документів: після прийому й щороку в дату прийому. Повідомлення в застосунку й лист; без облікового запису — лист на робочу пошту. Вимкнено — нічого не надсилається.', false, now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key = 'hr-personal-data-reminder';");
        }
    }
}
