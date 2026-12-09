using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class Slice4ReviewTemplates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:onboarding.checkpoints-backfilled:inapp')::uuid, 'onboarding.checkpoints-backfilled', 'inapp', 'Пропущені точки адаптації: {{ newcomer_name }}', E'Справу {{ newcomer_name }} ({{ position }}, {{ department }}) заведено з датою виходу в минулому: контрольні точки днів {{ days }} позначено пропущеними. Заповніть їх за потреби: {{ link }}', now()) on conflict (code, channel) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from notify.template where code = 'onboarding.checkpoints-backfilled';");
        }
    }
}
