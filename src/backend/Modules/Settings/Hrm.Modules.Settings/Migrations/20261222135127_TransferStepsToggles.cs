using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class TransferStepsToggles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:hr-requests.pay-review')::uuid, 'hr-requests.pay-review', 'БВ-2', 'Перевірка окладу C&B у переведенні', 'Запит на переведення з новим окладом спершу перевіряє C&B, потім погоджує інша людина. Стосується запитів, надісланих після ввімкнення. Вимкнено — запит погоджують без цього кроку.', true, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:hr-events.access-changes')::uuid, 'hr-events.access-changes', 'БВ-2', 'Зміна доступів після переведення', 'Після реєстрації наказу про переведення ІТ отримує задачу змінити доступи працівника: сторінка «Зміна доступів», вхідна дія, стан у картці кадрової події. Потребує тоглу hr-events. Вимкнено — сторінка повертає 404, вхідної дії немає.', true, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:hr-events.access-days')::uuid, 'hr-events.access-days', '1', now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key in ('hr-requests.pay-review', 'hr-events.access-changes');");
            migrationBuilder.Sql(@"delete from settings.setting where key = 'hr-events.access-days';");
        }
    }
}
