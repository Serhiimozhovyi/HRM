using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class ExternalRecipientAndRecruitingTemplates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "recipient_kind",
                schema: "notify",
                table: "email_outbox",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "user");

            // -- Шаблони Scriban зрізу 1 (українською, припущення — підтвердити з рекрутингом). Ідемпотентно за (code, channel).

            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:candidate.received:email')::uuid, 'candidate.received', 'email', 'Ми отримали ваше резюме — {{ vacancy }}', E'Добрий день, {{ candidate_name }}!\n\nДякуємо, що відгукнулися на вакансію «{{ vacancy }}» ({{ department }}). Ми отримали ваше резюме й розглянемо його найближчим часом. Про результат повідомимо окремо.\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");

            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:candidate.interview-invite:email')::uuid, 'candidate.interview-invite', 'email', 'Запрошення на співбесіду — {{ vacancy }}', E'Добрий день, {{ candidate_name }}!\n\nМи хочемо запросити вас на співбесіду щодо вакансії «{{ vacancy }}» ({{ department }}). Наш рекрутер зв’яжеться з вами, щоб узгодити дату й час.\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");

            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:candidate.handed-to-manager:email')::uuid, 'candidate.handed-to-manager', 'email', 'Ваше резюме передано керівнику — {{ vacancy }}', E'Добрий день, {{ candidate_name }}!\n\nВашу кандидатуру на вакансію «{{ vacancy }}» ({{ department }}) передано керівнику підрозділу. Ми повідомимо про наступні кроки.\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");

            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:candidate.security-check:email')::uuid, 'candidate.security-check', 'email', 'Наступний етап відбору — {{ vacancy }}', E'Добрий день, {{ candidate_name }}!\n\nВи проходите відбір на вакансію «{{ vacancy }}» ({{ department }}). Наступний етап — стандартна перевірка. Рекрутер зв’яжеться з вами, якщо знадобиться додаткова інформація.\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");

            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:candidate.offer:email')::uuid, 'candidate.offer', 'email', 'Пропозиція роботи — {{ vacancy }}', E'Добрий день, {{ candidate_name }}!\n\nМи раді запропонувати вам роботу на посаді «{{ vacancy }}» ({{ department }}). Рекрутер зв’яжеться з вами, щоб обговорити умови й наступні кроки.\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");

            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:candidate.rejected:email')::uuid, 'candidate.rejected', 'email', 'Відповідь щодо вашої кандидатури — {{ vacancy }}', E'Добрий день, {{ candidate_name }}!\n\nДякуємо за інтерес до вакансії «{{ vacancy }}» ({{ department }}) і час, який ви приділили відбору. На жаль, цього разу ми не можемо запропонувати вам цю позицію. Ми збережемо ваше резюме й зв’яжемося, якщо з’явиться підходяща вакансія.\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");

            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:application.manager-notice:inapp')::uuid, 'application.manager-notice', 'inapp', 'Кандидат на етапі «{{ stage }}»: {{ vacancy }}', E'Кандидата {{ candidate_name }} переведено на етап «{{ stage }}» за вакансією «{{ vacancy }}» ({{ department }}).', now()) on conflict (code, channel) do nothing;");

            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:application.manager-notice:email')::uuid, 'application.manager-notice', 'email', 'Talent OS: кандидат на етапі «{{ stage }}» — {{ vacancy }}', E'Вітаємо!\n\nКандидата {{ candidate_name }} переведено на етап «{{ stage }}» за вакансією «{{ vacancy }}» (підрозділ «{{ department }}»).\nКартка кандидата в Talent OS: {{ link }}\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");

            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:application.sla-overdue:inapp')::uuid, 'application.sla-overdue', 'inapp', 'Прострочено етап: {{ candidate_name }}', E'Кандидат {{ candidate_name }} (вакансія «{{ vacancy }}») затримався на етапі «{{ stage }}»: строк минув {{ due_date }}.', now()) on conflict (code, channel) do nothing;");

            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:vacancy.age:inapp')::uuid, 'vacancy.age', 'inapp', 'Вакансія відкрита понад {{ days }} днів: {{ vacancy }}', E'Вакансія «{{ vacancy }}» ({{ department }}) відкрита вже понад {{ days }} днів.', now()) on conflict (code, channel) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("delete from notify.template where code like 'candidate.%' or code in ('application.manager-notice', 'application.sla-overdue', 'vacancy.age');");

            migrationBuilder.DropColumn(
                name: "recipient_kind",
                schema: "notify",
                table: "email_outbox");
        }
    }
}
