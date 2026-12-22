using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Onboarding.Migrations
{
    /// <inheritdoc />
    public partial class CaseControl : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "document_required",
                schema: "onboard",
                table: "exit_task",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "paper_original",
                schema: "onboard",
                table: "exit_task",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "archive_ack_at",
                schema: "onboard",
                table: "exit_case",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "archive_ack_by",
                schema: "onboard",
                table: "exit_case",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "archive_ref",
                schema: "onboard",
                table: "exit_case",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "settled_on",
                schema: "onboard",
                table: "exit_case",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "settlement_ref",
                schema: "onboard",
                table: "exit_case",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "document_required",
                schema: "onboard",
                table: "checklist_item",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "document_required",
                schema: "onboard",
                table: "case_task",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "paper_original",
                schema: "onboard",
                table: "case_task",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // Єдиний кадровий документ типового шаблону прийому. Пункти чинних справ не змінюються: зведення не заповнюється минулими документами.
            migrationBuilder.Sql(@"update onboard.checklist_item i set document_required = true
from onboard.checklist_template t
where t.id = i.template_id and t.is_default and i.process = 'onboarding' and i.category = 'hr_document' and i.title = 'Посадова інструкція: ознайомити';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "document_required",
                schema: "onboard",
                table: "exit_task");

            migrationBuilder.DropColumn(
                name: "paper_original",
                schema: "onboard",
                table: "exit_task");

            migrationBuilder.DropColumn(
                name: "archive_ack_at",
                schema: "onboard",
                table: "exit_case");

            migrationBuilder.DropColumn(
                name: "archive_ack_by",
                schema: "onboard",
                table: "exit_case");

            migrationBuilder.DropColumn(
                name: "archive_ref",
                schema: "onboard",
                table: "exit_case");

            migrationBuilder.DropColumn(
                name: "settled_on",
                schema: "onboard",
                table: "exit_case");

            migrationBuilder.DropColumn(
                name: "settlement_ref",
                schema: "onboard",
                table: "exit_case");

            migrationBuilder.DropColumn(
                name: "document_required",
                schema: "onboard",
                table: "checklist_item");

            migrationBuilder.DropColumn(
                name: "document_required",
                schema: "onboard",
                table: "case_task");

            migrationBuilder.DropColumn(
                name: "paper_original",
                schema: "onboard",
                table: "case_task");
        }
    }
}
