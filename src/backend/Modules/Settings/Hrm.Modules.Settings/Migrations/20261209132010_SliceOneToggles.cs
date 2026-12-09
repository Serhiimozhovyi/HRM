using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class SliceOneToggles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // -- Тогли зрізу 1 (ADR-0006): ідемпотентно, усі вимкнено; Local вмикає Migrator.
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:files.antivirus')::uuid, 'files.antivirus', '—', 'Антивірусна перевірка файлів', 'Вмикає перевірку завантажених файлів через ClamAV (Files:ClamAv). Вимкнено — файли приймаються зі статусом skipped.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:recruiting.candidates')::uuid, 'recruiting.candidates', '—', 'Кандидати й воронка', 'Вмикає кандидатів, заявки на вакансії, воронку з SLA, карту найму, публікації та денні джоби recruiting-sla і vacancy-age. Вимкнено — ендпоінти повертають 404, джоби нічого не роблять.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:recruiting.letters')::uuid, 'recruiting.letters', '—', 'Листи кандидатам', 'Вмикає автоматичні листи кандидату на переході етапу воронки й перегляд листа. Вимкнено — листи не ставляться в чергу.', false, now()) on conflict (key) do nothing;");

            // -- Налаштування зрізу 1: значення за замовчуванням (код має ті самі константи).
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:files.max-bytes')::uuid, 'files.max-bytes', '20971520', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:files.allowed-extensions')::uuid, 'files.allowed-extensions', 'pdf,doc,docx,rtf,odt,jpg,png', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:recruiting.duplicate-similarity')::uuid, 'recruiting.duplicate-similarity', '0.6', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:recruiting.vacancy-age-days')::uuid, 'recruiting.vacancy-age-days', '60,90', now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("delete from settings.feature_toggle where key in ('files.antivirus', 'recruiting.candidates', 'recruiting.letters'); delete from settings.setting where key in ('files.max-bytes', 'files.allowed-extensions', 'recruiting.duplicate-similarity', 'recruiting.vacancy-age-days');");
        }
    }
}
