using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class EngagementToggles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // eNPS і звернення «маю намір звільнитися» вимкнені, доки HR не підтвердить правила (Q-390, Q-396); КРІ й календар нікого, крім керівника, не зачіпають.
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:engagement.enps')::uuid, 'engagement.enps', 'БВ-5', 'eNPS і план заходів', 'Вмикає анонімне опитування eNPS, його результати за підрозділами з приховуванням малих груп і план заходів зі світлофором. Вимкнено — сторінок немає, нові опитування не запускаються, а розпочате завершиться у свій строк.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:engagement.kpi')::uuid, 'engagement.kpi', 'БВ-5', 'Річні КРІ посад', 'Вмикає вкладку «КРІ» в кабінеті керівника: цілі, ваги й факт за посадами підрозділу. Вимкнено — вкладки немає, введені дані зберігаються.', true, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:engagement.agenda')::uuid, 'engagement.agenda', 'БВ-5', 'Календар задач керівника', 'Вмикає вкладку «Календар» в кабінеті керівника: власні зустрічі з нотатками, задачі й строки вхідних дій. Вимкнено — вкладки й нагадувань немає, записи зберігаються.', true, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:offboarding.leave-intent')::uuid, 'offboarding.leave-intent', 'БВ-8', 'Звернення «маю намір звільнитися»', 'Працівник може конфіденційно повідомити HR-партнера свого підрозділу, що думає про звільнення. Керівник і кадровик звернення не бачать. Вимкнено — форми й списку немає, подані звернення зберігаються у свій строк.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:engagement.kpi-yellow-from')::uuid, 'engagement.kpi-yellow-from', '80', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:engagement.enps-remind-days')::uuid, 'engagement.enps-remind-days', '2', now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.setting where key in ('engagement.kpi-yellow-from', 'engagement.enps-remind-days');");
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key in ('engagement.enps', 'engagement.kpi', 'engagement.agenda', 'offboarding.leave-intent');");
        }
    }
}
