using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Compensation.Migrations
{
    /// <inheritdoc />
    public partial class ImportRunEnterprises : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Підприємства імпортера з областю «підприємство» (null — область «все»): журнал імпортів фільтрується за областю переглядача. Наявні рядки
            // (null) бачить лише область «все».
            migrationBuilder.AddColumn<Guid[]>(
                name: "enterprise_ids",
                schema: "comp",
                table: "import_run",
                type: "uuid[]",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "enterprise_ids",
                schema: "comp",
                table: "import_run");
        }
    }
}
