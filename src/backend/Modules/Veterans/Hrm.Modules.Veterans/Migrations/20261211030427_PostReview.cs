using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Veterans.Migrations
{
    /// <summary>Зміни після рев'ю PR 1: позначка «координатор поза областю картки» (джоба синхронізації, вид вхідних керівнику супроводу).</summary>
    public partial class PostReview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "coordinator_out_of_scope_since",
                schema: "veterans",
                table: "veteran_case",
                type: "date",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "coordinator_out_of_scope_since",
                schema: "veterans",
                table: "veteran_case");
        }
    }
}
