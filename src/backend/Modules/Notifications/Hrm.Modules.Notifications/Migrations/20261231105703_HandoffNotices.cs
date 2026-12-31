using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class HandoffNotices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:portal.questionnaire-submitted:inapp')::uuid, 'portal.questionnaire-submitted', 'inapp', 'Анкету кандидата заповнено: {{ vacancy }}', E'Кандидат на «{{ vacancy }}» ({{ department }}) надіслав анкету. Перевірте її та виправте помилки.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:portal.questionnaire-security:inapp')::uuid, 'portal.questionnaire-security', 'inapp', 'Нова анкета для перевірки: {{ vacancy }}', E'Кандидат на «{{ vacancy }}» ({{ department }}) надіслав анкету. Розділ для служби безпеки й документи — за посиланням.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:portal.questionnaire-verified:inapp')::uuid, 'portal.questionnaire-verified', 'inapp', 'Анкету перевірено: {{ vacancy }}', E'Кадровик перевірив анкету кандидата на «{{ vacancy }}» ({{ department }}). Можна рухати кандидата далі.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:application.manager-decided:inapp')::uuid, 'application.manager-decided', 'inapp', 'Керівник вирішив щодо кандидата: {{ vacancy }}', E'Керівник вніс рішення щодо кандидата на «{{ vacancy }}» ({{ department }}). Саме рішення — на картці найму.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:application.security-checked:inapp')::uuid, 'application.security-checked', 'inapp', 'Служба безпеки завершила перевірку: {{ vacancy }}', E'Внесено висновок служби безпеки щодо кандидата на «{{ vacancy }}» ({{ department }}). Висновок — на картці найму.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:vacancy.opened:inapp')::uuid, 'vacancy.opened', 'inapp', 'Нова вакансія: {{ position }}', E'Заявку на підбір погоджено, вакансію «{{ position }}» відкрито. Можна додавати кандидатів і публікувати оголошення.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:recruiting.offer.salary-needed:inapp')::uuid, 'recruiting.offer.salary-needed', 'inapp', 'Внесіть оклад в офер: {{ position }}', E'Офер на посаду «{{ position }}» ({{ department }}) чекає окладу. Без нього офер не можна подати на погодження.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:recruiting.offer.salary-needed:email')::uuid, 'recruiting.offer.salary-needed', 'email', 'HRM: офер чекає окладу — {{ position }}', E'Офер на посаду «{{ position }}» ({{ department }}) чекає окладу. Без нього офер не можна подати на погодження.\n\nВідкрийте HRM AgriChain, розділ «Підбір», і внесіть оклад.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:hr-events.access-change:inapp')::uuid, 'hr-events.access-change', 'inapp', 'Змініть доступи після переведення: {{ number }}', E'Наказ про переведення зареєстровано ({{ department }}). Змініть доступи працівника до {{ date }} і позначте задачу виконаною.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:hr-events.access-change:email')::uuid, 'hr-events.access-change', 'email', 'HRM: змініть доступи після переведення — {{ number }}', E'Наказ про переведення зареєстровано ({{ department }}). Змініть доступи працівника до {{ date }} і позначте задачу виконаною.\n\nВідкрийте HRM AgriChain, розділ «Зміна доступів».', now()) on conflict (code, channel) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from notify.template where code in ('portal.questionnaire-submitted', 'portal.questionnaire-security', 'portal.questionnaire-verified', 'application.manager-decided', 'application.security-checked', 'vacancy.opened', 'recruiting.offer.salary-needed', 'hr-events.access-change');");
        }
    }
}
