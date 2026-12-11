using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class IdpTemplatesWithoutTitle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Після рев'ю PR 3: назва плану — вільний текст (може розкрити резерв чи ПД), тож у листах і повідомленнях працівнику її немає: лише загальне
            // формулювання, кінець періоду й посилання. Перезаписуємо й змінені адміністратором шаблони — {{ plan }} більше не передається.
            migrationBuilder.Sql(@"update notify.template set subject = 'Ваш план розвитку', body = 'Для вас складено план розвитку (до {{ date }}). Ознайомтеся з ним: {{ link }}' where code = 'development.idp-activated' and channel = 'inapp';");
            migrationBuilder.Sql(@"update notify.template set subject = 'Ваш план розвитку', body = E'Для вас складено план розвитку (до {{ date }}). Ознайомтеся з ним у HRM: {{ link }}\n\nЦей лист сформовано автоматично.' where code = 'development.idp-activated' and channel = 'email';");
            migrationBuilder.Sql(@"update notify.template set subject = 'План розвитку змінено', body = 'Ваш план розвитку (до {{ date }}) змінено. Перегляньте зміни й підтвердьте ознайомлення: {{ link }}' where code = 'development.idp-updated' and channel = 'inapp';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"update notify.template set body = 'Для вас складено план розвитку «{{ plan }}» (до {{ date }}). Ознайомтеся з ним: {{ link }}' where code = 'development.idp-activated' and channel = 'inapp';");
            migrationBuilder.Sql(@"update notify.template set body = E'Для вас складено план розвитку «{{ plan }}» (до {{ date }}). Ознайомтеся з ним у HRM: {{ link }}\n\nЦей лист сформовано автоматично.' where code = 'development.idp-activated' and channel = 'email';");
            migrationBuilder.Sql(@"update notify.template set body = 'План розвитку «{{ plan }}» змінено. Перегляньте зміни й підтвердьте ознайомлення: {{ link }}' where code = 'development.idp-updated' and channel = 'inapp';");
        }
    }
}
