using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Development.Migrations
{
    /// <inheritdoc />
    public partial class LmsExchangeStatus : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid[]>(
                name: "assignment_ids",
                schema: "develop",
                table: "lms_exchange",
                type: "uuid[]",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "status",
                schema: "develop",
                table: "lms_exchange",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "done");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "assignment_ids",
                schema: "develop",
                table: "lms_exchange");

            migrationBuilder.DropColumn(
                name: "status",
                schema: "develop",
                table: "lms_exchange");
        }
    }
}
