using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class BulkAndNamesToggles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // API для інтерфейсу найму, PR 2: тогли вимкнено за замовчуванням (у Local вмикає LocalSeeder), ліміт масової дії.
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:recruiting.bulk')::uuid, 'recruiting.bulk', '—', 'Масові дії над кандидатами', 'Вмикає масові дії списку кандидатів: додати на вакансію, перевести на етап, перевести в кадровий резерв (за списком id чи умовою фільтра, до recruiting.bulk-max записів). Ризикована операція: вмикаємо після перевірки на стенді. Вимкнено — ендпоінти 404.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:psych.names-on-demand')::uuid, 'psych.names-on-demand', '—', 'Імена клієнтів лише за окремою дією', 'Ім''я клієнта (і посада з підрозділом знімка Org) зникає зі списку консультацій, розкладу, картки й історії: інтерфейс показує код клієнта, а ім''я віддає окремий запит після запису в журнал доступу. Також список консультацій і розклад показують лише власні (головний бачить чужий розклад і картки). Вмикати разом із фронтендом v4. Вимкнено — поведінка як раніше.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:recruiting.bulk-max')::uuid, 'recruiting.bulk-max', '500', now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("delete from settings.feature_toggle where key in ('recruiting.bulk', 'psych.names-on-demand');");
            migrationBuilder.Sql("delete from settings.setting where key = 'recruiting.bulk-max';");
        }
    }
}
