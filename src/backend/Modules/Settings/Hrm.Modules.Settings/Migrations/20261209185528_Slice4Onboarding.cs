using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class Slice4Onboarding : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:onboarding')::uuid, 'onboarding', '—', 'Адаптація: план, справи, задачі', 'Вмикає модуль адаптації: справи новачків, шаблони чек-листів, задачі, погодження, welcome-лист і джоби onboarding-daily. Вимкнено — ендпоінти повертають 404, джоби нічого не роблять.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:onboarding.auto-create')::uuid, 'onboarding.auto-create', '—', 'Адаптація: автосправа з події «прийнято»', 'Створює справу адаптації з події hired рекрутингу. Вимкнено — справи створює кадровик вручну.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:onboarding.welcome-auto-send')::uuid, 'onboarding.welcome-auto-send', '—', 'Адаптація: автовідправка welcome-листа', 'Надсилає welcome-лист новачку на особистий email, щойно в справі є дата виходу й адреса. Вимкнено — кадровик надсилає лист вручну.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:onboarding.reminders')::uuid, 'onboarding.reminders', '—', 'Адаптація: нагадування й ескалація', 'Вмикає нагадування про строки задач і точок, ескалацію до HRBP та джоб onboarding-reminders.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:onboarding.probation')::uuid, 'onboarding.probation', '—', 'Адаптація: випробувальний термін', 'Вмикає контрольні точки, анкети, рішення керівника по випробувальному терміну й підтвердження наказу.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:onboarding.newcomer-cabinet')::uuid, 'onboarding.newcomer-cabinet', '—', 'Адаптація: «Мій план» новачка й наставника', 'Вмикає кабінет новачка й наставника та прив''язку до облікового запису за підтвердженим робочим email.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:onboarding.retention')::uuid, 'onboarding.retention', '—', 'Адаптація: строки зберігання', 'Вмикає джоб onboarding-retention: знеособлення скасованих справ після строку зберігання.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:onboarding.probation-days')::uuid, 'onboarding.probation-days', '90', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:onboarding.probation-max-days')::uuid, 'onboarding.probation-max-days', '180', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:onboarding.checkpoint-days')::uuid, 'onboarding.checkpoint-days', '1,3,7,30,90', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:onboarding.remind-before-days')::uuid, 'onboarding.remind-before-days', '2', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:onboarding.escalate-after-days')::uuid, 'onboarding.escalate-after-days', '3', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:onboarding.checkpoint-grace-days')::uuid, 'onboarding.checkpoint-grace-days', '5', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:onboarding.decision-remind-days')::uuid, 'onboarding.decision-remind-days', '14,3', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:onboarding.retention-days')::uuid, 'onboarding.retention-days', '180', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:onboarding.welcome-template')::uuid, 'onboarding.welcome-template', 'onboarding.welcome', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:onboarding.welcome-bring')::uuid, 'onboarding.welcome-bring', 'паспорт; РНОКПП; військово-обліковий документ (за наявності); документ про освіту; трудова книжка (за наявності); фото 3×4', now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key like 'onboarding%'; delete from settings.setting where key like 'onboarding.%';");
        }
    }
}
