using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class TrainingRatingTemplate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Прохання оцінити навчання (БВ-3): без ПІБ, раз на захід.
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.rating-requested:inapp')::uuid, 'development.rating-requested', 'inapp', 'Оцініть навчання', 'Ви були на навчанні «{{ course }}» {{ date }}. Поставте оцінку від 1 до 5, це займе хвилину. Вашого імені поруч з оцінкою ніхто не побачить. Моє навчання: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.rating-requested:email')::uuid, 'development.rating-requested', 'email', 'Оцініть навчання', E'Ви були на навчанні «{{ course }}» {{ date }}. Поставте оцінку від 1 до 5, це займе хвилину. Вашого імені поруч з оцінкою ніхто не побачить. Моє навчання: {{ link }}\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from notify.template where code = 'development.rating-requested';");
        }
    }
}
