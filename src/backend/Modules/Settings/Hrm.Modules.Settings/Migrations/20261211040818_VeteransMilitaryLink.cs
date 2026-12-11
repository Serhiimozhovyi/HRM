using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class VeteransMilitaryLink : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Ветеранський напрям, PR 2 (TDD veterans-support, ADR-0020): тогл підказок з військового обліку вимкнено (у Local вмикає LocalSeeder); налаштування за замовчуванням (lookback, ретенція підказок, вікно перекриття стрічки).
            migrationBuilder.Sql(@"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (md5('settings.feature_toggle:veterans.military-link')::uuid, 'veterans.military-link', '—', 'Підказки з військового обліку', 'Джоба veterans-military-link і ендпоінти підказок (мобілізація, демобілізація з HR Admin). Потребує veterans.support і hr-military. Поза Local, CI і Testing — лише з Veterans:MilitaryLink:Approval.', false, now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:veterans.military-link.lookback-days')::uuid, 'veterans.military-link.lookback-days', '30', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:veterans.suggestion-retention-days')::uuid, 'veterans.suggestion-retention-days', '90', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:veterans.military-link.overlap-hours')::uuid, 'veterans.military-link.overlap-hours', '24', now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from settings.feature_toggle where key = 'veterans.military-link';");
            migrationBuilder.Sql(@"delete from settings.setting where key in ('veterans.military-link.lookback-days','veterans.suggestion-retention-days','veterans.military-link.overlap-hours');");
        }
    }
}
