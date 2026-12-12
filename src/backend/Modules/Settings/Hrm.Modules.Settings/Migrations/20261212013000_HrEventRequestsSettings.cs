using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class HrEventRequestsSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Кадрові події, PR 2 (TDD hr-events-orders): події з погоджених запитів HR. Тогл вимкнено (Local вмикає LocalSeeder).
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:hr-events.requests')::uuid, 'hr-events.requests', '—', 'Кадрові події з запитів HR', 'Погоджений запит на переведення чи зміну окладу відкриває кадрову подію в тій самій транзакції (ручне рішення, AI BPMS, звірка джобою); запит виконує подія, ручне «Виконано» — 409 use_hr_event; фаза requests джоби hr-events-sync відкриває події для погоджених раніше запитів. Потребує тоглу hr-events. Вимкнено — запити виконуються вручну, як до зрізу.', false, now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key = 'hr-events.requests';");
        }
    }
}
