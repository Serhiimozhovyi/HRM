using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Recruiting.Migrations
{
    /// <inheritdoc />
    public partial class CandidatesAndPipeline : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:PostgresExtension:pg_trgm", ",,");

            migrationBuilder.AddColumn<int>(
                name: "age_notified_days",
                schema: "recruit",
                table: "vacancy",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "closed_at",
                schema: "recruit",
                table: "vacancy",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "candidate_source",
                schema: "recruit",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_candidate_source", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "pipeline_stage",
                schema: "recruit",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    sla_days = table.Column<int>(type: "integer", nullable: true),
                    is_terminal = table.Column<bool>(type: "boolean", nullable: false),
                    candidate_template = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    notify_manager = table.Column<bool>(type: "boolean", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pipeline_stage", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "vacancy_publication",
                schema: "recruit",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    vacancy_id = table.Column<Guid>(type: "uuid", nullable: false),
                    site = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    url = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    published_on = table.Column<DateOnly>(type: "date", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_vacancy_publication", x => x.id);
                    table.ForeignKey(
                        name: "fk_vacancy_publication_vacancy_vacancy_id",
                        column: x => x.vacancy_id,
                        principalSchema: "recruit",
                        principalTable: "vacancy",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "candidate",
                schema: "recruit",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    full_name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    email = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    phones = table.Column<List<string>>(type: "text[]", nullable: false),
                    city = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    source_id = table.Column<Guid>(type: "uuid", nullable: false),
                    consent_given_on = table.Column<DateOnly>(type: "date", nullable: false),
                    merged_into_id = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_candidate", x => x.id);
                    table.ForeignKey(
                        name: "fk_candidate_candidate_merged_into_id",
                        column: x => x.merged_into_id,
                        principalSchema: "recruit",
                        principalTable: "candidate",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_candidate_candidate_source_source_id",
                        column: x => x.source_id,
                        principalSchema: "recruit",
                        principalTable: "candidate_source",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "application",
                schema: "recruit",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    candidate_id = table.Column<Guid>(type: "uuid", nullable: false),
                    vacancy_id = table.Column<Guid>(type: "uuid", nullable: false),
                    department_id = table.Column<Guid>(type: "uuid", nullable: false),
                    stage_code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    stage_entered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    sla_due_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    reject_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    recruiter_id = table.Column<Guid>(type: "uuid", nullable: true),
                    sla_notified_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_application", x => x.id);
                    table.ForeignKey(
                        name: "fk_application_candidate_candidate_id",
                        column: x => x.candidate_id,
                        principalSchema: "recruit",
                        principalTable: "candidate",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_application_vacancy_vacancy_id",
                        column: x => x.vacancy_id,
                        principalSchema: "recruit",
                        principalTable: "vacancy",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "candidate_file",
                schema: "recruit",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    candidate_id = table.Column<Guid>(type: "uuid", nullable: false),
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
                    table.PrimaryKey("pk_candidate_file", x => x.id);
                    table.ForeignKey(
                        name: "fk_candidate_file_candidate_candidate_id",
                        column: x => x.candidate_id,
                        principalSchema: "recruit",
                        principalTable: "candidate",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "candidate_identity",
                schema: "recruit",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    candidate_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    value = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_candidate_identity", x => x.id);
                    table.ForeignKey(
                        name: "fk_candidate_identity_candidate_candidate_id",
                        column: x => x.candidate_id,
                        principalSchema: "recruit",
                        principalTable: "candidate",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "application_comment",
                schema: "recruit",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    application_id = table.Column<Guid>(type: "uuid", nullable: false),
                    text = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_application_comment", x => x.id);
                    table.ForeignKey(
                        name: "fk_application_comment_application_application_id",
                        column: x => x.application_id,
                        principalSchema: "recruit",
                        principalTable: "application",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "manager_decision",
                schema: "recruit",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    application_id = table.Column<Guid>(type: "uuid", nullable: false),
                    decision = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    comment = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_manager_decision", x => x.id);
                    table.ForeignKey(
                        name: "fk_manager_decision_application_application_id",
                        column: x => x.application_id,
                        principalSchema: "recruit",
                        principalTable: "application",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "scorecard",
                schema: "recruit",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    application_id = table.Column<Guid>(type: "uuid", nullable: false),
                    stage_code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    scores = table.Column<string>(type: "jsonb", nullable: false),
                    recommendation = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    comment = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_scorecard", x => x.id);
                    table.ForeignKey(
                        name: "fk_scorecard_application_application_id",
                        column: x => x.application_id,
                        principalSchema: "recruit",
                        principalTable: "application",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "stage_transition",
                schema: "recruit",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    application_id = table.Column<Guid>(type: "uuid", nullable: false),
                    from_stage = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    to_stage = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    changed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    comment = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    letter_sent = table.Column<bool>(type: "boolean", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stage_transition", x => x.id);
                    table.ForeignKey(
                        name: "fk_stage_transition_application_application_id",
                        column: x => x.application_id,
                        principalSchema: "recruit",
                        principalTable: "application",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_application_candidate_id_vacancy_id",
                schema: "recruit",
                table: "application",
                columns: new[] { "candidate_id", "vacancy_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_application_department_id",
                schema: "recruit",
                table: "application",
                column: "department_id");

            migrationBuilder.CreateIndex(
                name: "ix_application_sla_pending",
                schema: "recruit",
                table: "application",
                column: "sla_due_at",
                filter: "status = 'Active' and sla_notified_at is null");

            migrationBuilder.CreateIndex(
                name: "ix_application_vacancy_id_stage_code",
                schema: "recruit",
                table: "application",
                columns: new[] { "vacancy_id", "stage_code" });

            migrationBuilder.CreateIndex(
                name: "ix_application_comment_application_id",
                schema: "recruit",
                table: "application_comment",
                column: "application_id");

            migrationBuilder.CreateIndex(
                name: "ix_candidate_merged_into_id",
                schema: "recruit",
                table: "candidate",
                column: "merged_into_id");

            migrationBuilder.CreateIndex(
                name: "ix_candidate_source_id",
                schema: "recruit",
                table: "candidate",
                column: "source_id");

            migrationBuilder.CreateIndex(
                name: "ix_candidate_file_candidate_id",
                schema: "recruit",
                table: "candidate_file",
                column: "candidate_id");

            migrationBuilder.CreateIndex(
                name: "ix_candidate_file_file_id",
                schema: "recruit",
                table: "candidate_file",
                column: "file_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_candidate_identity_candidate_id",
                schema: "recruit",
                table: "candidate_identity",
                column: "candidate_id");

            migrationBuilder.CreateIndex(
                name: "ix_candidate_identity_name_trgm",
                schema: "recruit",
                table: "candidate_identity",
                column: "value",
                filter: "kind = 'name'")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });

            migrationBuilder.CreateIndex(
                name: "ux_candidate_identity_email_phone",
                schema: "recruit",
                table: "candidate_identity",
                columns: new[] { "kind", "value" },
                unique: true,
                filter: "kind in ('email', 'phone')");

            migrationBuilder.CreateIndex(
                name: "ix_candidate_source_code",
                schema: "recruit",
                table: "candidate_source",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_manager_decision_application_id",
                schema: "recruit",
                table: "manager_decision",
                column: "application_id");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_stage_code",
                schema: "recruit",
                table: "pipeline_stage",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_scorecard_application_id",
                schema: "recruit",
                table: "scorecard",
                column: "application_id");

            migrationBuilder.CreateIndex(
                name: "ix_stage_transition_application_id_changed_at",
                schema: "recruit",
                table: "stage_transition",
                columns: new[] { "application_id", "changed_at" });

            migrationBuilder.CreateIndex(
                name: "ix_vacancy_publication_vacancy_id",
                schema: "recruit",
                table: "vacancy_publication",
                column: "vacancy_id");

            // -- Довідники зрізу 1 (БВ-7, БВ-10): ідемпотентно за code. SLA етапів — припущення, підтвердити з рекрутингом.

            migrationBuilder.Sql(@"insert into recruit.pipeline_stage (id, code, name, sort_order, sla_days, is_terminal, candidate_template, notify_manager, is_active, created_at) values (md5('recruit.pipeline_stage:received')::uuid, 'received', 'Резюме отримано', 10, 2, false, 'candidate.received', false, true, now()) on conflict (code) do nothing;");

            migrationBuilder.Sql(@"insert into recruit.pipeline_stage (id, code, name, sort_order, sla_days, is_terminal, candidate_template, notify_manager, is_active, created_at) values (md5('recruit.pipeline_stage:screening')::uuid, 'screening', 'Скринінг', 20, 3, false, null, false, true, now()) on conflict (code) do nothing;");

            migrationBuilder.Sql(@"insert into recruit.pipeline_stage (id, code, name, sort_order, sla_days, is_terminal, candidate_template, notify_manager, is_active, created_at) values (md5('recruit.pipeline_stage:hr_interview')::uuid, 'hr_interview', 'Співбесіда з HR', 30, 5, false, 'candidate.interview-invite', false, true, now()) on conflict (code) do nothing;");

            migrationBuilder.Sql(@"insert into recruit.pipeline_stage (id, code, name, sort_order, sla_days, is_terminal, candidate_template, notify_manager, is_active, created_at) values (md5('recruit.pipeline_stage:manager_interview')::uuid, 'manager_interview', 'Співбесіда з керівником', 40, 5, false, 'candidate.handed-to-manager', true, true, now()) on conflict (code) do nothing;");

            migrationBuilder.Sql(@"insert into recruit.pipeline_stage (id, code, name, sort_order, sla_days, is_terminal, candidate_template, notify_manager, is_active, created_at) values (md5('recruit.pipeline_stage:security_check')::uuid, 'security_check', 'Перевірка СБ', 50, 5, false, 'candidate.security-check', false, true, now()) on conflict (code) do nothing;");

            migrationBuilder.Sql(@"insert into recruit.pipeline_stage (id, code, name, sort_order, sla_days, is_terminal, candidate_template, notify_manager, is_active, created_at) values (md5('recruit.pipeline_stage:psych_check')::uuid, 'psych_check', 'Перевірка психолога', 60, 5, false, null, false, true, now()) on conflict (code) do nothing;");

            migrationBuilder.Sql(@"insert into recruit.pipeline_stage (id, code, name, sort_order, sla_days, is_terminal, candidate_template, notify_manager, is_active, created_at) values (md5('recruit.pipeline_stage:offer')::uuid, 'offer', 'Офер', 70, 3, false, 'candidate.offer', false, true, now()) on conflict (code) do nothing;");

            migrationBuilder.Sql(@"insert into recruit.pipeline_stage (id, code, name, sort_order, sla_days, is_terminal, candidate_template, notify_manager, is_active, created_at) values (md5('recruit.pipeline_stage:hired')::uuid, 'hired', 'Найм', 80, null, true, null, false, true, now()) on conflict (code) do nothing;");

            migrationBuilder.Sql(@"insert into recruit.pipeline_stage (id, code, name, sort_order, sla_days, is_terminal, candidate_template, notify_manager, is_active, created_at) values (md5('recruit.pipeline_stage:rejected')::uuid, 'rejected', 'Відмова', 90, null, true, 'candidate.rejected', false, true, now()) on conflict (code) do nothing;");

            migrationBuilder.Sql(@"insert into recruit.candidate_source (id, code, name, sort_order, is_active, created_at) values (md5('recruit.candidate_source:work.ua')::uuid, 'work.ua', 'Work.ua', 10, true, now()) on conflict (code) do nothing;");

            migrationBuilder.Sql(@"insert into recruit.candidate_source (id, code, name, sort_order, is_active, created_at) values (md5('recruit.candidate_source:robota.ua')::uuid, 'robota.ua', 'Robota.ua', 20, true, now()) on conflict (code) do nothing;");

            migrationBuilder.Sql(@"insert into recruit.candidate_source (id, code, name, sort_order, is_active, created_at) values (md5('recruit.candidate_source:linkedin')::uuid, 'linkedin', 'LinkedIn', 30, true, now()) on conflict (code) do nothing;");

            migrationBuilder.Sql(@"insert into recruit.candidate_source (id, code, name, sort_order, is_active, created_at) values (md5('recruit.candidate_source:facebook')::uuid, 'facebook', 'Facebook', 40, true, now()) on conflict (code) do nothing;");

            migrationBuilder.Sql(@"insert into recruit.candidate_source (id, code, name, sort_order, is_active, created_at) values (md5('recruit.candidate_source:instagram')::uuid, 'instagram', 'Instagram', 50, true, now()) on conflict (code) do nothing;");

            migrationBuilder.Sql(@"insert into recruit.candidate_source (id, code, name, sort_order, is_active, created_at) values (md5('recruit.candidate_source:latifundist')::uuid, 'latifundist', 'Latifundist', 60, true, now()) on conflict (code) do nothing;");

            migrationBuilder.Sql(@"insert into recruit.candidate_source (id, code, name, sort_order, is_active, created_at) values (md5('recruit.candidate_source:referral')::uuid, 'referral', 'Рекомендація', 70, true, now()) on conflict (code) do nothing;");

            migrationBuilder.Sql(@"insert into recruit.candidate_source (id, code, name, sort_order, is_active, created_at) values (md5('recruit.candidate_source:internal-base')::uuid, 'internal-base', 'Внутрішня база', 80, true, now()) on conflict (code) do nothing;");

            migrationBuilder.Sql(@"insert into recruit.candidate_source (id, code, name, sort_order, is_active, created_at) values (md5('recruit.candidate_source:direct-search')::uuid, 'direct-search', 'Прямий пошук', 90, true, now()) on conflict (code) do nothing;");

            migrationBuilder.Sql(@"insert into recruit.candidate_source (id, code, name, sort_order, is_active, created_at) values (md5('recruit.candidate_source:other')::uuid, 'other', 'Інше', 100, true, now()) on conflict (code) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "application_comment",
                schema: "recruit");

            migrationBuilder.DropTable(
                name: "candidate_file",
                schema: "recruit");

            migrationBuilder.DropTable(
                name: "candidate_identity",
                schema: "recruit");

            migrationBuilder.DropTable(
                name: "manager_decision",
                schema: "recruit");

            migrationBuilder.DropTable(
                name: "pipeline_stage",
                schema: "recruit");

            migrationBuilder.DropTable(
                name: "scorecard",
                schema: "recruit");

            migrationBuilder.DropTable(
                name: "stage_transition",
                schema: "recruit");

            migrationBuilder.DropTable(
                name: "vacancy_publication",
                schema: "recruit");

            migrationBuilder.DropTable(
                name: "application",
                schema: "recruit");

            migrationBuilder.DropTable(
                name: "candidate",
                schema: "recruit");

            migrationBuilder.DropTable(
                name: "candidate_source",
                schema: "recruit");

            migrationBuilder.DropColumn(
                name: "age_notified_days",
                schema: "recruit",
                table: "vacancy");

            migrationBuilder.DropColumn(
                name: "closed_at",
                schema: "recruit",
                table: "vacancy");

            migrationBuilder.AlterDatabase()
                .OldAnnotation("Npgsql:PostgresExtension:pg_trgm", ",,");
        }
    }
}
