using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class TelegramToggle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // ADR-0042, Q-13, Q-14, Q-126. Вимкнено: бота, токена й погодження СБ ще немає (припущення — підтвердити).
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:notifications.telegram')::uuid, 'notifications.telegram', 'БВ-5', 'Нагадування в Telegram', 'Нагадування про навчання й план адаптації тим, хто сам підключив Telegram або отримав код від відповідального. Без ПІБ, оцінок і причин. Вимкнено, доки ІТ не дасть бота, а СБ не погодить канал (ADR-0042).', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"update settings.feature_toggle set purpose = 'Погоджений допис публікує в канал бот. Потребує підключеного Telegram і каналу дописів (ADR-0042); без нього допис публікують вручну.' where key = 'veterans.telegram-bot';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key = 'notifications.telegram';");
        }
    }
}
