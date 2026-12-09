using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class SliceTwoToggles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // -- Тогли зрізу 2 (ADR-0006): ідемпотентно, усі вимкнено; Local вмикає Migrator.
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:portal.questionnaires')::uuid, 'portal.questionnaires', '—', 'Анкета кандидата за посиланням', 'Вмикає анкету кандидата: публічні ендпоінти Hrm.Public (/public/v1/questionnaire) і API працівників /api/v1/portal. Вимкнено — вони повертають 404.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:portal.auto-send')::uuid, 'portal.auto-send', '—', 'Автоматичне надсилання анкети', 'Вмикає автоматичне створення анкети й лист із посиланням, коли заявку кандидата переведено на етап «Перевірка СБ». Вимкнено — анкету надсилає рекрутер вручну.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:portal.retention')::uuid, 'portal.retention', '—', 'Ретенція анкет', 'Вмикає щоденну джобу portal-retention: видаляє анкети кандидатів без найму й їхні документи після строку Settings portal.retention-days. Вимкнено — джоба нічого не робить.', false, now()) on conflict (key) do nothing;");

            // -- Налаштування зрізу 2: значення за замовчуванням (код має ті самі константи). Строк зберігання 180 днів — припущення, підтвердити з юристом.
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:portal.link-ttl-days')::uuid, 'portal.link-ttl-days', '7', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:portal.retention-days')::uuid, 'portal.retention-days', '180', now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("delete from settings.feature_toggle where key in ('portal.questionnaires', 'portal.auto-send', 'portal.retention'); delete from settings.setting where key in ('portal.link-ttl-days', 'portal.retention-days');");
        }
    }
}
