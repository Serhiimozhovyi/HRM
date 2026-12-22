using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Development.Migrations
{
    /// <inheritdoc />
    public partial class ReserveProposals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "reserve_proposal_decision",
                schema: "develop",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    rule_id = table.Column<Guid>(type: "uuid", nullable: false),
                    nomination_id = table.Column<Guid>(type: "uuid", nullable: false),
                    person_id = table.Column<Guid>(type: "uuid", nullable: false),
                    decision = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_reserve_proposal_decision", x => x.id);
                    table.ForeignKey(
                        name: "fk_reserve_proposal_decision_assignment_rule_rule_id",
                        column: x => x.rule_id,
                        principalSchema: "develop",
                        principalTable: "assignment_rule",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_reserve_proposal_decision_nomination_nomination_id",
                        column: x => x.nomination_id,
                        principalSchema: "develop",
                        principalTable: "nomination",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_reserve_proposal_decision_nomination_id_rule_id_person_id",
                schema: "develop",
                table: "reserve_proposal_decision",
                columns: new[] { "nomination_id", "rule_id", "person_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_reserve_proposal_decision_person_id",
                schema: "develop",
                table: "reserve_proposal_decision",
                column: "person_id");

            migrationBuilder.CreateIndex(
                name: "ix_reserve_proposal_decision_rule_id",
                schema: "develop",
                table: "reserve_proposal_decision",
                column: "rule_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "reserve_proposal_decision",
                schema: "develop");
        }
    }
}
