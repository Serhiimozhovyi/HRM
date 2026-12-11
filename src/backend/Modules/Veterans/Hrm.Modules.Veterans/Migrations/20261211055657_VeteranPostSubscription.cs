using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Veterans.Migrations
{
    /// <inheritdoc />
    public partial class VeteranPostSubscription : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "posts_subscribed_at",
                schema: "veterans",
                table: "veteran_case",
                type: "timestamp with time zone",
                nullable: true);
            // Ветерани PR 3 (рев'ю): момент підписки на дописи — повтор розсилки виконаної публікації не дописує тих, хто підписався після неї. Наявні підписки —
            // від створення картки (точнішого моменту немає).
            migrationBuilder.Sql("update veterans.veteran_case set posts_subscribed_at = created_at where subscribe_posts and posts_subscribed_at is null;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "posts_subscribed_at",
                schema: "veterans",
                table: "veteran_case");
        }
    }
}
