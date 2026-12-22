using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class NextStageLetter : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Загальний лист для етапів, у яких власного тексту немає (БВ-10): назви етапу не містить, бо вона внутрішня.
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:candidate.next-stage:email')::uuid, 'candidate.next-stage', 'email', 'Наступний етап відбору: {{ vacancy }}', E'Добрий день, {{ candidate_name }}!\n\nВи перейшли на наступний етап відбору на вакансію «{{ vacancy }}» ({{ department }}). Рекрутер зв’яжеться з вами й розповість, що далі.\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("delete from notify.template where code = 'candidate.next-stage';");

        }
    }
}
