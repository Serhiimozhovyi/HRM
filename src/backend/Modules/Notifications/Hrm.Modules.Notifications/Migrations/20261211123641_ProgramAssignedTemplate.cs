using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class ProgramAssignedTemplate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Розвиток персоналу, зріз 2, PR 1: один лист на запис на програму (назва програми, кількість курсів, найпізніший строк; без ПІБ).
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.program-assigned:inapp')::uuid, 'development.program-assigned', 'inapp', 'Вас записано на програму навчання', 'Вас записано на програму «{{ program }}» (курсів: {{ count }}, обов''язкові — до {{ date }}). Моє навчання: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.program-assigned:email')::uuid, 'development.program-assigned', 'email', 'Вас записано на програму навчання', E'Вас записано на програму «{{ program }}» (курсів: {{ count }}, обов''язкові — до {{ date }}). Моє навчання: {{ link }}\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from notify.template where code = 'development.program-assigned';");
        }
    }
}
