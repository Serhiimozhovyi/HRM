using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.CandidatePortal.Migrations
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "portal");

            migrationBuilder.CreateTable(
                name: "questionnaire",
                schema: "portal",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    candidate_id = table.Column<Guid>(type: "uuid", nullable: false),
                    application_id = table.Column<Guid>(type: "uuid", nullable: false),
                    vacancy_id = table.Column<Guid>(type: "uuid", nullable: false),
                    department_id = table.Column<Guid>(type: "uuid", nullable: false),
                    vacancy_title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    department_name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    template_version = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    data = table.Column<string>(type: "jsonb", nullable: false),
                    corrections = table.Column<string>(type: "jsonb", nullable: false),
                    sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    opened_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    submitted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    verified_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    verified_by = table.Column<Guid>(type: "uuid", nullable: true),
                    transferred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    transferred_by = table.Column<Guid>(type: "uuid", nullable: true),
                    hired_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    future_person_id = table.Column<Guid>(type: "uuid", nullable: true),
                    purged_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_questionnaire", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "form_link",
                schema: "portal",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    questionnaire_id = table.Column<Guid>(type: "uuid", nullable: false),
                    token_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    open_count = table.Column<int>(type: "integer", nullable: false),
                    revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_form_link", x => x.id);
                    table.ForeignKey(
                        name: "fk_form_link_questionnaire_questionnaire_id",
                        column: x => x.questionnaire_id,
                        principalSchema: "portal",
                        principalTable: "questionnaire",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "questionnaire_document",
                schema: "portal",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    questionnaire_id = table.Column<Guid>(type: "uuid", nullable: false),
                    file_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_questionnaire_document", x => x.id);
                    table.ForeignKey(
                        name: "fk_questionnaire_document_questionnaire_questionnaire_id",
                        column: x => x.questionnaire_id,
                        principalSchema: "portal",
                        principalTable: "questionnaire",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "otp",
                schema: "portal",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    form_link_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    consumed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_otp", x => x.id);
                    table.ForeignKey(
                        name: "fk_otp_form_link_form_link_id",
                        column: x => x.form_link_id,
                        principalSchema: "portal",
                        principalTable: "form_link",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "outgoing_email",
                schema: "portal",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    form_link_id = table.Column<Guid>(type: "uuid", nullable: false),
                    secret_protected = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    queued_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_outgoing_email", x => x.id);
                    table.ForeignKey(
                        name: "fk_outgoing_email_form_link_form_link_id",
                        column: x => x.form_link_id,
                        principalSchema: "portal",
                        principalTable: "form_link",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "session",
                schema: "portal",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    form_link_id = table.Column<Guid>(type: "uuid", nullable: false),
                    questionnaire_id = table.Column<Guid>(type: "uuid", nullable: false),
                    token_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_session", x => x.id);
                    table.ForeignKey(
                        name: "fk_session_form_link_form_link_id",
                        column: x => x.form_link_id,
                        principalSchema: "portal",
                        principalTable: "form_link",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_form_link_questionnaire_id",
                schema: "portal",
                table: "form_link",
                column: "questionnaire_id");

            migrationBuilder.CreateIndex(
                name: "ix_form_link_token_hash",
                schema: "portal",
                table: "form_link",
                column: "token_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_otp_form_link_id_created_at",
                schema: "portal",
                table: "otp",
                columns: new[] { "form_link_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_outgoing_email_form_link_id",
                schema: "portal",
                table: "outgoing_email",
                column: "form_link_id");

            migrationBuilder.CreateIndex(
                name: "ix_questionnaire_application_id",
                schema: "portal",
                table: "questionnaire",
                column: "application_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_questionnaire_department_id",
                schema: "portal",
                table: "questionnaire",
                column: "department_id");

            migrationBuilder.CreateIndex(
                name: "ix_questionnaire_status_created_at",
                schema: "portal",
                table: "questionnaire",
                columns: new[] { "status", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_questionnaire_document_file_id",
                schema: "portal",
                table: "questionnaire_document",
                column: "file_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_questionnaire_document_questionnaire_id",
                schema: "portal",
                table: "questionnaire_document",
                column: "questionnaire_id");

            migrationBuilder.CreateIndex(
                name: "ix_session_form_link_id",
                schema: "portal",
                table: "session",
                column: "form_link_id");

            migrationBuilder.CreateIndex(
                name: "ix_session_questionnaire_id",
                schema: "portal",
                table: "session",
                column: "questionnaire_id");

            migrationBuilder.CreateIndex(
                name: "ix_session_token_hash",
                schema: "portal",
                table: "session",
                column: "token_hash",
                unique: true);

            // Роль публічного хоста (SDR-0001): створюється, лише якщо роль мігратора це дозволяє; інакше — DBA за інструкцією
            // в deploy/ (CREATE ROLE hrm_public LOGIN PASSWORD ...; далі міграція видасть гранти при наступному запуску).
            migrationBuilder.Sql(@"do $$ begin
  if not exists (select 1 from pg_roles where rolname = 'hrm_public') then
    begin
      create role hrm_public nologin;
    exception when insufficient_privilege then
      raise notice 'Роль hrm_public не створено: у ролі мігратора немає CREATEROLE. Створіть її за інструкцією в deploy/.';
    end;
  end if;
end $$;");

            // Матриця грантів hrm_public: portal (select, insert, update; delete лише для службових таблиць), files.file (метадані
            // власних документів: select, insert, delete), settings (тогли й налаштування, лише читання), platform.outbox_message
            // (insert), audit.change_log (insert). Жодних recruit, org, access, notify.
            migrationBuilder.Sql(@"do $$ begin
  if exists (select 1 from pg_roles where rolname = 'hrm_public') then
    grant usage on schema portal, files, settings, platform, audit to hrm_public;
    grant select, insert, update on all tables in schema portal to hrm_public;
    grant delete on portal.session, portal.otp, portal.questionnaire_document to hrm_public;
    alter default privileges in schema portal grant select, insert, update on tables to hrm_public;
    grant select, insert, delete on files.file to hrm_public;
    grant select on settings.feature_toggle, settings.setting to hrm_public;
    grant insert on platform.outbox_message to hrm_public;
    grant insert on audit.change_log to hrm_public;
  end if;
end $$;");
        }
        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"do $$ begin
  if exists (select 1 from pg_roles where rolname = 'hrm_public') then
    revoke all on files.file, settings.feature_toggle, settings.setting, platform.outbox_message, audit.change_log from hrm_public;
  end if;
end $$;");

            migrationBuilder.DropTable(
                name: "otp",
                schema: "portal");

            migrationBuilder.DropTable(
                name: "outgoing_email",
                schema: "portal");

            migrationBuilder.DropTable(
                name: "questionnaire_document",
                schema: "portal");

            migrationBuilder.DropTable(
                name: "session",
                schema: "portal");

            migrationBuilder.DropTable(
                name: "form_link",
                schema: "portal");

            migrationBuilder.DropTable(
                name: "questionnaire",
                schema: "portal");
        }
    }
}
