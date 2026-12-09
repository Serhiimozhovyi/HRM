using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Audit.Migrations
{
    /// <inheritdoc />
    public partial class AiActor : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "actor_kind",
                schema: "audit",
                table: "access_log",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "user");

            migrationBuilder.AddColumn<Guid>(
                name: "ai_task_id",
                schema: "audit",
                table: "access_log",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_access_log_ai_task_id",
                schema: "audit",
                table: "access_log",
                column: "ai_task_id",
                filter: "ai_task_id is not null");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_access_log_ai_task_id",
                schema: "audit",
                table: "access_log");

            migrationBuilder.DropColumn(
                name: "actor_kind",
                schema: "audit",
                table: "access_log");

            migrationBuilder.DropColumn(
                name: "ai_task_id",
                schema: "audit",
                table: "access_log");
        }
    }
}
