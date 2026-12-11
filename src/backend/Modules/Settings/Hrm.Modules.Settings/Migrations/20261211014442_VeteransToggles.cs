using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class VeteransToggles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Ветеранський напрям, зріз 1 (TDD veterans-support): тогли вимкнено за замовчуванням (у Local вмикає LocalSeeder), налаштування за замовчуванням.
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:veterans')::uuid, 'veterans', '—', 'Ветеранський напрям', 'Модуль: ендпоінти /api/v1/veterans, вхідні дії, джоби veterans-*.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:veterans.support')::uuid, 'veterans.support', '—', 'Персональний супровід ветеранів', 'Реєстр карток, запити з наступною дією, історія, передача. Поза Local, CI і Testing — лише з Veterans:PersonalSupport:Approval.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:veterans.reminders')::uuid, 'veterans.reminders', '—', 'Нагадування супроводу', 'Листи й повідомлення про наступні дії й зустрічі (лише код і номер). Потребує veterans і veterans.support.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:veterans.meeting-reminder-days')::uuid, 'veterans.meeting-reminder-days', '2', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:veterans.case-retention-days')::uuid, 'veterans.case-retention-days', '1095', now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key in ('veterans','veterans.support','veterans.reminders');");
            migrationBuilder.Sql(@"delete from settings.setting where key in ('veterans.meeting-reminder-days','veterans.case-retention-days');");
        }
    }
}
