using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Development.Migrations
{
    /// <inheritdoc />
    public partial class ReserveChangeTrail : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "closed_by_user_id",
                schema: "develop",
                table: "nomination",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "mentor_set_at",
                schema: "develop",
                table: "nomination",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "mentor_set_by_user_id",
                schema: "develop",
                table: "nomination",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "archived_at",
                schema: "develop",
                table: "key_position",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "archived_by_user_id",
                schema: "develop",
                table: "key_position",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "closed_by_user_id",
                schema: "develop",
                table: "nomination");

            migrationBuilder.DropColumn(
                name: "mentor_set_at",
                schema: "develop",
                table: "nomination");

            migrationBuilder.DropColumn(
                name: "mentor_set_by_user_id",
                schema: "develop",
                table: "nomination");

            migrationBuilder.DropColumn(
                name: "archived_at",
                schema: "develop",
                table: "key_position");

            migrationBuilder.DropColumn(
                name: "archived_by_user_id",
                schema: "develop",
                table: "key_position");
        }
    }
}
