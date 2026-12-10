using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class AbsenceTogglesAndSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:org.absence-import')::uuid, 'org.absence-import', '—', 'Імпорт відсутностей з Excel', 'Дозволяє кадровику завантажувати файл відсутностей, графіка відпусток і залишків (ручний адаптер порту IAbsenceSource; є на всіх середовищах до підключення 1С). Вимкнено — ендпоінт повертає 404. Local увімкнено, на інших середовищах вмикає адміністратор перед першим файлом.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:org.absence-sync')::uuid, 'org.absence-sync', '—', 'Синхронізація відсутностей джобою', 'Вмикає джобу AbsenceSyncJob (кожні 2 години за Києвом), що забирає відсутності через порт IAbsenceSource. У Local і CI працює заглушка з вигаданими даними; на PredProd і Prod вимкнено до реального адаптера 1С (Q-11, Q-57).', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:manager-cabinet.absences')::uuid, 'manager-cabinet.absences', '—', 'Кабінет керівника: відсутності команди', 'Вмикає секції зрізу 2: «Стан працівників» на головній, календар відсутностей і графік відпусток (/manager/absences), «Найближчі строки» і позначку «відсутній до» в «Команді». Дані — з копії 1С в Org (файл кадровика чи заглушка Local/CI). Вимкнено — секції зникають, ендпоінти повертають 404.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:org.absence-kind-map')::uuid, 'org.absence-kind-map', '{""Щорічна відпустка"":""annual_leave"",""Відпустка без збереження заробітної плати"":""unpaid_leave"",""Лікарняний"":""sick_leave"",""Відпустка по вагітності та пологах"":""maternity_leave"",""Відпустка по догляду за дитиною"":""maternity_leave"",""Військова служба"":""other"",""Навчальна відпустка"":""other"",""Інша відпустка"":""other""}', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:org.absence-window-back-days')::uuid, 'org.absence-window-back-days', '31', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:org.absence-window-forward-days')::uuid, 'org.absence-window-forward-days', '366', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:org.absence-retention-months')::uuid, 'org.absence-retention-months', '24', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:manager-cabinet.absence-max-range-days')::uuid, 'manager-cabinet.absence-max-range-days', '93', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:manager-cabinet.overlap-pct')::uuid, 'manager-cabinet.overlap-pct', '30', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:manager-cabinet.overlap-min-group')::uuid, 'manager-cabinet.overlap-min-group', '3', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:manager-cabinet.deadline-days')::uuid, 'manager-cabinet.deadline-days', '30', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:manager-cabinet.long-absence-days')::uuid, 'manager-cabinet.long-absence-days', '30', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:manager-cabinet.vacation-balance-warn-days')::uuid, 'manager-cabinet.vacation-balance-warn-days', '28', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:manager-cabinet.absence-stale-hours')::uuid, 'manager-cabinet.absence-stale-hours', '48', now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key in ('org.absence-import','org.absence-sync','manager-cabinet.absences'); delete from settings.setting where key in ('org.absence-kind-map','org.absence-window-back-days','org.absence-window-forward-days','org.absence-retention-months','manager-cabinet.absence-max-range-days','manager-cabinet.overlap-pct','manager-cabinet.overlap-min-group','manager-cabinet.deadline-days','manager-cabinet.long-absence-days','manager-cabinet.vacation-balance-warn-days','manager-cabinet.absence-stale-hours');");
        }
    }
}
