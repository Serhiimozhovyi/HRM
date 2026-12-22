using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Recruiting.Migrations
{
    /// <inheritdoc />
    public partial class OfferSending : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "offer_required",
                schema: "recruit",
                table: "vacancy",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "decline_reason",
                schema: "recruit",
                table: "offer",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "letter_sent",
                schema: "recruit",
                table: "offer",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "responded_at",
                schema: "recruit",
                table: "offer",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "sent_at",
                schema: "recruit",
                table: "offer",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "sent_by",
                schema: "recruit",
                table: "offer",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_offer_awaiting",
                schema: "recruit",
                table: "offer",
                column: "respond_by",
                filter: "status = 'sent'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_offer_awaiting",
                schema: "recruit",
                table: "offer");

            migrationBuilder.DropColumn(
                name: "offer_required",
                schema: "recruit",
                table: "vacancy");

            migrationBuilder.DropColumn(
                name: "decline_reason",
                schema: "recruit",
                table: "offer");

            migrationBuilder.DropColumn(
                name: "letter_sent",
                schema: "recruit",
                table: "offer");

            migrationBuilder.DropColumn(
                name: "responded_at",
                schema: "recruit",
                table: "offer");

            migrationBuilder.DropColumn(
                name: "sent_at",
                schema: "recruit",
                table: "offer");

            migrationBuilder.DropColumn(
                name: "sent_by",
                schema: "recruit",
                table: "offer");
        }
    }
}
