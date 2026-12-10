using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class Offboarding : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:offboarding')::uuid, 'offboarding', '—', 'Звільнення: обхідний лист і наказ', 'Вмикає процес звільнення: справи, обхідні листи, підтвердження керівника, «Мій вихід», шаблони звільнення й джоб offboarding-daily. Вимкнено — ендпоінти звільнення повертають 404, джоб нічого не робить.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:offboarding.exit-interview')::uuid, 'offboarding.exit-interview', '—', 'Звільнення: анкета й аналітика причин', 'Вмикає анкети звільнення (власна, зі слів, на папері, відмова), перегляд HRBP і агрегати з порогом малих груп. Вимкнено — ці ендпоінти повертають 404.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:offboarding.deactivate-account')::uuid, 'offboarding.deactivate-account', '—', 'Звільнення: вимкнення облікового запису', 'Вимикає обліковий запис HRM наступного дня після останнього робочого дня о 00:15 за Києвом. Вимкнено — джоб лише змінює статус справи.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:offboarding.org-reconcile')::uuid, 'offboarding.org-reconcile', '—', 'Звільнення: звірка дати з Org', 'Знімок дати закінчення з Org і вхідна дія кадровику, коли дата розходиться з останнім днем. В Org HRM не пише.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:offboarding.deactivate-at')::uuid, 'offboarding.deactivate-at', '00:15', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:offboarding.analytics-min-group')::uuid, 'offboarding.analytics-min-group', '5', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:offboarding.interview-retention-days')::uuid, 'offboarding.interview-retention-days', '1095', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:offboarding.cancelled-retention-days')::uuid, 'offboarding.cancelled-retention-days', '180', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:offboarding.rehire-comment-required-on-no')::uuid, 'offboarding.rehire-comment-required-on-no', 'true', now()) on conflict (key) do nothing;");

        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key like 'offboarding%'; delete from settings.setting where key like 'offboarding.%';");

        }
    }
}
