using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class PsychGroupFeedbackTemplate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Психологія, зріз 3, PR 5: запрошення в анонімне опитування — лише дата заходу, без виду, назви й ведучого.
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:care.group-feedback:inapp')::uuid, 'care.group-feedback', 'inapp', 'Опитування після заходу', E'Поділіться враженнями про захід {{ date }}: коротке анонімне опитування в розділі «Мої записи». Відповідь не пов''язана з вашим ім''ям.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:care.group-feedback:email')::uuid, 'care.group-feedback', 'email', 'Опитування після заходу', E'Поділіться враженнями про захід {{ date }}: коротке анонімне опитування в розділі «Мої записи». Відповідь не пов''язана з вашим ім''ям.\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from notify.template where code = 'care.group-feedback';");
        }
    }
}
