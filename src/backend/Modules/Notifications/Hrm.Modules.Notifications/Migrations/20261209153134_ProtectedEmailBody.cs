using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class ProtectedEmailBody : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "body_protected",
                schema: "notify",
                table: "email_outbox",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "ix_email_outbox_dedupe_key",
                schema: "notify",
                table: "email_outbox",
                column: "dedupe_key");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_email_outbox_dedupe_key",
                schema: "notify",
                table: "email_outbox");

            migrationBuilder.DropColumn(
                name: "body_protected",
                schema: "notify",
                table: "email_outbox");
        }
    }
}
