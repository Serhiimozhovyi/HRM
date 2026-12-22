using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Psychology.Migrations
{
    /// <inheritdoc />
    public partial class ConsultationTopics : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddUniqueConstraint(
                name: "ak_topics_code",
                schema: "psych",
                table: "topic",
                column: "code");

            migrationBuilder.CreateTable(
                name: "consultation_topic",
                schema: "psych",
                columns: table => new
                {
                    consultation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    topic_code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_consultation_topic", x => new { x.consultation_id, x.topic_code });
                    table.ForeignKey(
                        name: "fk_consultation_topic_consultation_consultation_id",
                        column: x => x.consultation_id,
                        principalSchema: "psych",
                        principalTable: "consultation",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_consultation_topic_topics_topic_code",
                        column: x => x.topic_code,
                        principalSchema: "psych",
                        principalTable: "topic",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_consultation_topic_topic_code",
                schema: "psych",
                table: "consultation_topic",
                column: "topic_code");

            // Класифікатор — 13 тем ТЗ-П §3.2 (Q-312). Коди з тим самим змістом лишаються з назвою з ТЗ; теми, яких у ТЗ немає, лише
            // деактивуються (ADR-0006): у вже заповнених картках вони лишаються видимими.
            migrationBuilder.Sql(@"
insert into psych.topic (id, code, title, active, sort, created_at) values
  (md5('psych.topic:emotional_state')::uuid, 'emotional_state', 'Емоційний стан', true, 10, now()),
  (md5('psych.topic:stress')::uuid, 'stress', 'Стрес та адаптація', true, 20, now()),
  (md5('psych.topic:burnout')::uuid, 'burnout', 'Професійне вигорання', true, 30, now()),
  (md5('psych.topic:conflicts')::uuid, 'conflicts', 'Міжособистісні конфлікти', true, 40, now()),
  (md5('psych.topic:team_communication')::uuid, 'team_communication', 'Комунікація в колективі', true, 50, now()),
  (md5('psych.topic:manager_interaction')::uuid, 'manager_interaction', 'Труднощі у взаємодії з керівником', true, 60, now()),
  (md5('psych.topic:motivation')::uuid, 'motivation', 'Мотивація та професійний розвиток', true, 70, now()),
  (md5('psych.topic:personal_family')::uuid, 'personal_family', 'Особисті та сімейні обставини', true, 80, now()),
  (md5('psych.topic:loss')::uuid, 'loss', 'Переживання втрати та горювання', true, 90, now()),
  (md5('psych.topic:military_families')::uuid, 'military_families', 'Психоемоційна підтримка членів родин військовослужбовців', true, 100, now()),
  (md5('psych.topic:veteran_adaptation')::uuid, 'veteran_adaptation', 'Адаптація ветеранів до цивільного робочого середовища', true, 110, now()),
  (md5('psych.topic:veteran_return')::uuid, 'veteran_return', 'Повернення ветеранів до роботи або нове працевлаштування', true, 120, now()),
  (md5('psych.topic:other')::uuid, 'other', 'Інші запити', true, 130, now())
on conflict (code) do update set title = excluded.title, sort = excluded.sort;
update psych.topic set active = false, sort = sort + 200 where code in ('anxiety', 'relations', 'adaptation') and active;
");

            // Наявна тема картки стає її першим рядком; колонка topic_code лишається один реліз (TDD reporting-export §1).
            migrationBuilder.Sql(@"
insert into psych.consultation_topic (consultation_id, topic_code)
select c.id, c.topic_code from psych.consultation c join psych.topic t on t.code = c.topic_code
on conflict do nothing;
");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Нові теми не видаляються (на них може посилатися topic_code), лише повертаються активність і назви попередніх.
            migrationBuilder.Sql(@"
update psych.topic set active = true, sort = sort - 200 where code in ('anxiety', 'relations', 'adaptation') and not active;
update psych.topic set title = 'Стрес і перевантаження', sort = 10 where code = 'stress';
update psych.topic set title = 'Вигорання' where code = 'burnout';
update psych.topic set title = 'Втрата й горе', sort = 60 where code = 'loss';
update psych.topic set title = 'Інше', sort = 90 where code = 'other';
");

            migrationBuilder.DropTable(
                name: "consultation_topic",
                schema: "psych");

            migrationBuilder.DropUniqueConstraint(
                name: "ak_topics_code",
                schema: "psych",
                table: "topic");
        }
    }
}
