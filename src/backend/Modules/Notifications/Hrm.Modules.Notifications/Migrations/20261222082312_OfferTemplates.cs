using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class OfferTemplates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // -- Погодження оферу (БВ-ОФ-5): без ПІБ кандидата, окладу, умов і коментарів. Ідемпотентно за (code, channel).
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:recruiting.offer.approval-requested:inapp')::uuid, 'recruiting.offer.approval-requested', 'inapp', 'Погодьте офер: {{ position }}', E'Офер на посаду «{{ position }}» ({{ department }}) чекає на ваше погодження. Умови й рішення: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:recruiting.offer.approval-requested:email')::uuid, 'recruiting.offer.approval-requested', 'email', 'Погодьте офер: {{ position }}', E'Офер на посаду «{{ position }}» ({{ department }}) чекає на ваше погодження. Умови й рішення: {{ link }}\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:recruiting.offer.approved:inapp')::uuid, 'recruiting.offer.approved', 'inapp', 'Офер погоджено: {{ position }}', E'Офер на посаду «{{ position }}» ({{ department }}) погоджено. Його можна надсилати кандидату. Подробиці: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:recruiting.offer.approved:email')::uuid, 'recruiting.offer.approved', 'email', 'Офер погоджено: {{ position }}', E'Офер на посаду «{{ position }}» ({{ department }}) погоджено. Його можна надсилати кандидату. Подробиці: {{ link }}\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:recruiting.offer.returned:inapp')::uuid, 'recruiting.offer.returned', 'inapp', 'Офер повернуто: {{ position }}', E'Офер на посаду «{{ position }}» ({{ department }}) повернуто на доопрацювання. Пояснення погоджувача: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:recruiting.offer.returned:email')::uuid, 'recruiting.offer.returned', 'email', 'Офер повернуто: {{ position }}', E'Офер на посаду «{{ position }}» ({{ department }}) повернуто на доопрацювання. Пояснення погоджувача: {{ link }}\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from notify.template where code in ('recruiting.offer.approval-requested', 'recruiting.offer.approved', 'recruiting.offer.returned');");
        }
    }
}
