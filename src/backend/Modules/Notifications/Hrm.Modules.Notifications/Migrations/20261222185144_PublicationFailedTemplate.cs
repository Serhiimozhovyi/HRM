using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class PublicationFailedTemplate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:vacancy.publication-failed:inapp')::uuid, 'vacancy.publication-failed', 'inapp', 'Оголошення потребує уваги: {{ vacancy }}, {{ site }}', E'Сайт {{ site }} не виконав дію або сам зняв оголошення вакансії «{{ vacancy }}». Причина й кнопка повтору — на вкладці публікацій.', now()) on conflict (code, channel) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from notify.template where code = 'vacancy.publication-failed';");
        }
    }
}
