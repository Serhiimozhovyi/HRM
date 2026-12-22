using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class ManagerPeople : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Розвиток підрозділу в кабінеті керівника (БВ-8): увімкнено одразу; кожен блок відкриває власний дозвіл джерела.
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:manager-cabinet.people')::uuid, 'manager-cabinet.people', '—', 'Кабінет керівника: розвиток підрозділу', 'Показує адаптацію новачків, готовність наступників на ключові посади й навчання підрозділу. Наступники видно лише за правами кадрового резерву й без імен. Частка тих, хто пішов у перші місяці, потребує функції «Кабінет керівника: плинність». Вимкнено — вкладки немає.', true, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:manager-cabinet.early-leave-days-short')::uuid, 'manager-cabinet.early-leave-days-short', '90', now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.setting where key = 'manager-cabinet.early-leave-days-short';");
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key = 'manager-cabinet.people';");
        }
    }
}
