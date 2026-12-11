using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Development.Migrations
{
    /// <inheritdoc />
    public partial class TalentReserve : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "key_position",
                schema: "develop",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    position_id = table.Column<Guid>(type: "uuid", nullable: false),
                    department_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_key_position", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "nomination",
                schema: "develop",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    key_position_id = table.Column<Guid>(type: "uuid", nullable: false),
                    person_id = table.Column<Guid>(type: "uuid", nullable: false),
                    department_id = table.Column<Guid>(type: "uuid", nullable: false),
                    readiness = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    mentor_person_id = table.Column<Guid>(type: "uuid", nullable: true),
                    justification = table.Column<string>(type: "text", nullable: false),
                    source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    closed_reason = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    close_comment = table.Column<string>(type: "text", nullable: false),
                    nominated_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    nominated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_review_on = table.Column<DateOnly>(type: "date", nullable: false),
                    next_review_on = table.Column<DateOnly>(type: "date", nullable: false),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_nomination", x => x.id);
                    table.ForeignKey(
                        name: "fk_nomination_key_position_key_position_id",
                        column: x => x.key_position_id,
                        principalSchema: "develop",
                        principalTable: "key_position",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "nomination_review",
                schema: "develop",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    nomination_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reviewed_on = table.Column<DateOnly>(type: "date", nullable: false),
                    readiness = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    comment = table.Column<string>(type: "text", nullable: false),
                    by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_nomination_review", x => x.id);
                    table.ForeignKey(
                        name: "fk_nomination_review_nomination_nomination_id",
                        column: x => x.nomination_id,
                        principalSchema: "develop",
                        principalTable: "nomination",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_key_position_department_id_status",
                schema: "develop",
                table: "key_position",
                columns: new[] { "department_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_key_position_position_id_department_id",
                schema: "develop",
                table: "key_position",
                columns: new[] { "position_id", "department_id" },
                unique: true,
                filter: "status = 'active'");

            migrationBuilder.CreateIndex(
                name: "ix_nomination_department_id_status",
                schema: "develop",
                table: "nomination",
                columns: new[] { "department_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_nomination_key_position_id_person_id",
                schema: "develop",
                table: "nomination",
                columns: new[] { "key_position_id", "person_id" },
                unique: true,
                filter: "status = 'active'");

            migrationBuilder.CreateIndex(
                name: "ix_nomination_person_id",
                schema: "develop",
                table: "nomination",
                column: "person_id");

            migrationBuilder.CreateIndex(
                name: "ix_nomination_status_next_review_on",
                schema: "develop",
                table: "nomination",
                columns: new[] { "status", "next_review_on" });

            migrationBuilder.CreateIndex(
                name: "ix_nomination_review_nomination_id",
                schema: "develop",
                table: "nomination_review",
                column: "nomination_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "nomination_review",
                schema: "develop");

            migrationBuilder.DropTable(
                name: "nomination",
                schema: "develop");

            migrationBuilder.DropTable(
                name: "key_position",
                schema: "develop");
        }
    }
}
