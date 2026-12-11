using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class IdpTemplates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Розвиток персоналу, зріз 2, PR 3: повідомлення ІПР. Без цілей, дій, ПІБ і зв'язку з резервом; idp-updated — лише в застосунку (шаблону email немає).
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.idp-activated:inapp')::uuid, 'development.idp-activated', 'inapp', 'Ваш план розвитку', 'Для вас складено план розвитку «{{ plan }}» (до {{ date }}). Ознайомтеся з ним: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.idp-activated:email')::uuid, 'development.idp-activated', 'email', 'Ваш план розвитку', E'Для вас складено план розвитку «{{ plan }}» (до {{ date }}). Ознайомтеся з ним у HRM: {{ link }}\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.idp-updated:inapp')::uuid, 'development.idp-updated', 'inapp', 'План розвитку змінено', 'План розвитку «{{ plan }}» змінено. Перегляньте зміни й підтвердьте ознайомлення: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.idp-review-due:inapp')::uuid, 'development.idp-review-due', 'inapp', 'Час переглянути план розвитку', 'Наближається перегляд плану розвитку працівника ({{ department }}) — до {{ date }}: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.idp-review-due:email')::uuid, 'development.idp-review-due', 'email', 'Час переглянути план розвитку', E'Наближається перегляд плану розвитку працівника ({{ department }}) — до {{ date }}. Відкрийте план у HRM: {{ link }}\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from notify.template where code in ('development.idp-activated', 'development.idp-updated', 'development.idp-review-due');");
        }
    }
}
