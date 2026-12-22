using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class RequisitionDecisionTemplates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // -- Рішення за заявкою на підбір (ТЗ-Р 6.2): автору, без коментаря погоджувача. Ідемпотентно за (code, channel).
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:requisition.approved:inapp')::uuid, 'requisition.approved', 'inapp', 'Заявку погоджено: {{ position }}', E'Вашу заявку на підбір «{{ position }}» погоджено, вакансію відкрито. Подробиці: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:requisition.approved:email')::uuid, 'requisition.approved', 'email', 'Заявку погоджено: {{ position }}', E'Вашу заявку на підбір «{{ position }}» погоджено, вакансію відкрито. Подробиці: {{ link }}\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:requisition.rejected:inapp')::uuid, 'requisition.rejected', 'inapp', 'Заявку відхилено: {{ position }}', E'Вашу заявку на підбір «{{ position }}» відхилено. Причина в заявці: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:requisition.rejected:email')::uuid, 'requisition.rejected', 'email', 'Заявку відхилено: {{ position }}', E'Вашу заявку на підбір «{{ position }}» відхилено. Причина в заявці: {{ link }}\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:requisition.returned:inapp')::uuid, 'requisition.returned', 'inapp', 'Доопрацюйте заявку: {{ position }}', E'Вашу заявку на підбір «{{ position }}» повернуто на доопрацювання. Що змінити, написано в заявці: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:requisition.returned:email')::uuid, 'requisition.returned', 'email', 'Доопрацюйте заявку: {{ position }}', E'Вашу заявку на підбір «{{ position }}» повернуто на доопрацювання. Що змінити, написано в заявці: {{ link }}\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from notify.template where code in ('requisition.approved', 'requisition.rejected', 'requisition.returned');");
        }
    }
}
