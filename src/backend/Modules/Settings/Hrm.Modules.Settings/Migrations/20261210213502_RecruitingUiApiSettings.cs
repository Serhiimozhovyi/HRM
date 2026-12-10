using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Settings.Migrations
{
    /// <inheritdoc />
    public partial class RecruitingUiApiSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:recruiting.facet-options-max')::uuid, 'recruiting.facet-options-max', '50', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:recruiting.views-max-per-user')::uuid, 'recruiting.views-max-per-user', '30', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:recruiting.search-max-limit')::uuid, 'recruiting.search-max-limit', '100', now()) on conflict (key) do nothing;");
            migrationBuilder.Sql(@"insert into settings.setting (id, key, value, created_at) values (md5('settings.setting:platform.idempotency-ttl-hours')::uuid, 'platform.idempotency-ttl-hours', '24', now()) on conflict (key) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("delete from settings.setting where key in ('recruiting.facet-options-max', 'recruiting.views-max-per-user', 'recruiting.search-max-limit', 'platform.idempotency-ttl-hours');");
        }
    }
}
