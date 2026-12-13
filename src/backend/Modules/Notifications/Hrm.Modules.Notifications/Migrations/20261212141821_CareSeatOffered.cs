using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class CareSeatOffered : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Психологія, зріз 3, PR 4: пропозиція місця з листа очікування — лише дата, час, формат і строк підтвердження.
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:care.seat-offered:inapp')::uuid, 'care.seat-offered', 'inapp', 'Звільнилося місце', E'Для вас звільнилося місце на {{ date }} о {{ time }} ({{ format }}). Підтвердіть до {{ until }} у розділі «Мої записи».', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:care.seat-offered:email')::uuid, 'care.seat-offered', 'email', 'Звільнилося місце', E'Для вас звільнилося місце на {{ date }} о {{ time }} ({{ format }}). Підтвердіть до {{ until }} у розділі «Мої записи».\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from notify.template where code = 'care.seat-offered';");
        }
    }
}
