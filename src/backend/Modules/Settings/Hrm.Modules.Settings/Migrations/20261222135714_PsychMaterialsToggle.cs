using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class PsychMaterialsToggle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Вимкнено, як і решта тоглів psych*: вмикає адміністратор після рішення щодо сховища файлів (ADR-0035).
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:psych.materials')::uuid, 'psych.materials', '—', 'Бібліотека матеріалів психологічної підтримки', 'Психологи публікують рекомендації, вправи й пам''ятки (текст, посилання, файл), працівники читають їх у розділі «Підтримка». Хто що читав, не фіксується. Файли зберігає спільне сховище файлів (ADR-0035). Вимкнено — ендпоінти й сторінки відповідають 404.', false, now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("delete from settings.feature_toggle where key = 'psych.materials';");
        }
    }
}
