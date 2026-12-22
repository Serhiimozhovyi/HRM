using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Psychology.Migrations
{
    /// <inheritdoc />
    public partial class AssessmentProcedures : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_assessment_application_activity",
                schema: "psych",
                table: "assessment");

            migrationBuilder.CreateTable(
                name: "assessment_procedure",
                schema: "psych",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    assessment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    activity_type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    staff_id = table.Column<Guid>(type: "uuid", nullable: false),
                    held_on = table.Column<DateOnly>(type: "date", nullable: false),
                    consent_version = table.Column<int>(type: "integer", nullable: false),
                    consent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    consent_source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    conclusion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    finalized_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    amended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    comment_protected = table.Column<string>(type: "text", nullable: true),
                    adaptation_notes_protected = table.Column<string>(type: "text", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_assessment_procedure", x => x.id);
                    table.ForeignKey(
                        name: "fk_assessment_procedure_assessment_assessment_id",
                        column: x => x.assessment_id,
                        principalSchema: "psych",
                        principalTable: "assessment",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_assessment_procedure_staff_staff_id",
                        column: x => x.staff_id,
                        principalSchema: "psych",
                        principalTable: "staff",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            // Кожна наявна картка стає процедурою з тим самим id: шифротекст прив'язано до нього (AAD), тож тексти лише переносяться.
            // Дві картки однієї заявки (діагностика й співбесіда) зливаються в ранішу (Q-313): висновок — найсуворіший із переданих,
            // редакція — сума редакцій. Прийняття відповідальності лишається, лише коли той самий керівник прийняв усі передані «умовно» картки заявки.
            // Давні рядки access_log з id другої картки знаходяться за id її процедури.
            migrationBuilder.Sql(@"
insert into psych.assessment_procedure (id, assessment_id, activity_type, staff_id, held_on, consent_version, consent_at, consent_source, conclusion,
  status, finalized_at, revision, amended_at, comment_protected, adaptation_notes_protected, created_at, created_by, updated_at, updated_by)
select id, id, activity_type, staff_id, held_on, consent_version, consent_at, consent_source, conclusion,
  status, finalized_at, revision, amended_at, comment_protected, adaptation_notes_protected, created_at, created_by, updated_at, updated_by
from psych.assessment;

create temporary table assessment_merge on commit drop as
select a.id, first_value(a.id) over (partition by a.application_hash order by a.created_at, a.id) as keep_id
from psych.assessment a
where a.application_hash in (select application_hash from psych.assessment where application_hash is not null group by application_hash having count(*) > 1);

update psych.assessment_procedure p set assessment_id = m.keep_id from assessment_merge m where m.id = p.id and m.id <> m.keep_id;

update psych.assessment k set
  activity_type = x.activity_type, held_on = x.held_on, status = x.status, finalized_at = x.finalized_at, amended_at = x.amended_at,
  revision = x.revision, conclusion = x.conclusion,
  updated_at = x.changed_at,
  responsibility_by = case when x.accepted then x.responsibility_by end,
  responsibility_at = case when x.accepted then x.responsibility_at end,
  responsibility_revision = case when x.accepted then x.revision end
from (
  select m.keep_id,
    (array_agg(a.activity_type order by a.held_on desc, a.activity_type desc))[1] as activity_type,
    max(a.held_on) as held_on,
    case when bool_or(a.status = 'final') then 'final' else 'draft' end as status,
    max(a.finalized_at) as finalized_at, max(a.amended_at) as amended_at, sum(a.revision)::int as revision,
    (array_agg(a.conclusion order by (a.status = 'final') desc,
      case a.conclusion when 'not_recommended' then 3 when 'conditional' then 2 when 'recommended' then 1 else 0 end desc))[1] as conclusion,
    bool_or(a.status = 'final' and a.conclusion = 'conditional')
      and bool_and(a.status <> 'final' or a.conclusion <> 'conditional' or coalesce(a.responsibility_revision = a.revision, false))
      and count(distinct a.responsibility_by) filter (where a.status = 'final' and a.conclusion = 'conditional') = 1 as accepted,
    (array_agg(a.responsibility_by order by a.responsibility_at desc) filter (where a.status = 'final' and a.conclusion = 'conditional'
      and a.responsibility_revision = a.revision))[1] as responsibility_by,
    max(a.responsibility_at) filter (where a.status = 'final' and a.conclusion = 'conditional' and a.responsibility_revision = a.revision) as responsibility_at,
    max(coalesce(a.updated_at, a.created_at)) as changed_at
  from assessment_merge m join psych.assessment a on a.id = m.id group by m.keep_id) x
where k.id = x.keep_id;

delete from psych.assessment a using assessment_merge m where a.id = m.id and m.id <> m.keep_id;
drop table assessment_merge;
");

            migrationBuilder.DropColumn(
                name: "adaptation_notes_protected",
                schema: "psych",
                table: "assessment");

            migrationBuilder.DropColumn(
                name: "comment_protected",
                schema: "psych",
                table: "assessment");

            migrationBuilder.CreateIndex(
                name: "ux_assessment_application",
                schema: "psych",
                table: "assessment",
                column: "application_hash",
                unique: true,
                filter: "application_hash is not null");

            migrationBuilder.CreateIndex(
                name: "ix_assessment_procedure_held_on",
                schema: "psych",
                table: "assessment_procedure",
                column: "held_on");

            migrationBuilder.CreateIndex(
                name: "ix_assessment_procedure_staff_id_status",
                schema: "psych",
                table: "assessment_procedure",
                columns: new[] { "staff_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ux_assessment_procedure_activity",
                schema: "psych",
                table: "assessment_procedure",
                columns: new[] { "assessment_id", "activity_type" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Попередня версія не вміє показати картку з двома процедурами, а розділити її без ключа модуля не можна (ПІБ прив'язано до id
            // картки): відкат зупиняється без втрати даних, далі — виправлення вперед або відновлення з копії.
            migrationBuilder.Sql(@"
do $$ begin
  if exists (select 1 from psych.assessment_procedure where id <> assessment_id) then
    raise exception 'AssessmentProcedures: є картки з двома процедурами чи без першої, відкат утратив би дані';
  end if;
end $$;
");
            migrationBuilder.DropIndex(
                name: "ux_assessment_application",
                schema: "psych",
                table: "assessment");

            migrationBuilder.AddColumn<string>(
                name: "adaptation_notes_protected",
                schema: "psych",
                table: "assessment",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "comment_protected",
                schema: "psych",
                table: "assessment",
                type: "text",
                nullable: true);

            migrationBuilder.Sql(@"
update psych.assessment a set comment_protected = p.comment_protected, adaptation_notes_protected = p.adaptation_notes_protected
from psych.assessment_procedure p where p.id = a.id;
");

            migrationBuilder.DropTable(
                name: "assessment_procedure",
                schema: "psych");

            migrationBuilder.CreateIndex(
                name: "ux_assessment_application_activity",
                schema: "psych",
                table: "assessment",
                columns: new[] { "application_hash", "activity_type" },
                unique: true,
                filter: "application_hash is not null");
        }
    }
}
