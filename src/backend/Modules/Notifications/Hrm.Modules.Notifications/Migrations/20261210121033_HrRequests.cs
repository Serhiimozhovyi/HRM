using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class HrRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:hr-requests.submitted:inapp')::uuid, 'hr-requests.submitted', 'inapp', 'Запит {{ number }} чекає рішення', E'Новий запит «{{ type }}» ({{ number }}, {{ department }}) чекає вашого рішення: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:hr-requests.submitted:email')::uuid, 'hr-requests.submitted', 'email', 'Запит {{ number }} чекає рішення', E'Новий запит «{{ type }}» ({{ number }}, {{ department }}) чекає вашого рішення: {{ link }}\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:hr-requests.claimed:inapp')::uuid, 'hr-requests.claimed', 'inapp', 'Запит {{ number }} взято в роботу', E'Запит «{{ type }}» ({{ number }}) взято в роботу кадровиком: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:hr-requests.claimed:email')::uuid, 'hr-requests.claimed', 'email', 'Запит {{ number }} взято в роботу', E'Запит «{{ type }}» ({{ number }}) взято в роботу кадровиком: {{ link }}\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:hr-requests.decided:inapp')::uuid, 'hr-requests.decided', 'inapp', 'Запит {{ number }}: {{ outcome }}', E'По запиту «{{ type }}» ({{ number }}, {{ department }}) прийнято рішення: {{ outcome }}. Подробиці: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:hr-requests.decided:email')::uuid, 'hr-requests.decided', 'email', 'Запит {{ number }}: {{ outcome }}', E'По запиту «{{ type }}» ({{ number }}, {{ department }}) прийнято рішення: {{ outcome }}. Подробиці: {{ link }}\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:hr-requests.to-fulfil:inapp')::uuid, 'hr-requests.to-fulfil', 'inapp', 'Запит {{ number }} погоджено: потрібне виконання', E'Запит «{{ type }}» ({{ number }}, {{ department }}) погоджено й чекає виконання: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:hr-requests.to-fulfil:email')::uuid, 'hr-requests.to-fulfil', 'email', 'Запит {{ number }} погоджено: потрібне виконання', E'Запит «{{ type }}» ({{ number }}, {{ department }}) погоджено й чекає виконання: {{ link }}\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:hr-requests.question:inapp')::uuid, 'hr-requests.question', 'inapp', 'Питання по запиту {{ number }}', E'HR уточнює запит «{{ type }}» ({{ number }}). Відповідайте в картці запиту: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:hr-requests.question:email')::uuid, 'hr-requests.question', 'email', 'Питання по запиту {{ number }}', E'HR уточнює запит «{{ type }}» ({{ number }}). Відповідайте в картці запиту: {{ link }}\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:hr-requests.answer:inapp')::uuid, 'hr-requests.answer', 'inapp', 'Відповідь по запиту {{ number }}', E'Ініціатор відповів на питання по запиту «{{ type }}» ({{ number }}): {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:hr-requests.answer:email')::uuid, 'hr-requests.answer', 'email', 'Відповідь по запиту {{ number }}', E'Ініціатор відповів на питання по запиту «{{ type }}» ({{ number }}): {{ link }}\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:hr-requests.done:inapp')::uuid, 'hr-requests.done', 'inapp', 'Запит {{ number }} виконано', E'Запит «{{ type }}» ({{ number }}, {{ department }}) виконано: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:hr-requests.done:email')::uuid, 'hr-requests.done', 'email', 'Запит {{ number }} виконано', E'Запит «{{ type }}» ({{ number }}, {{ department }}) виконано: {{ link }}\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:hr-requests.cancelled:inapp')::uuid, 'hr-requests.cancelled', 'inapp', 'Запит {{ number }} скасовано', E'Запит «{{ type }}» ({{ number }}, {{ department }}) скасовано: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:hr-requests.cancelled:email')::uuid, 'hr-requests.cancelled', 'email', 'Запит {{ number }} скасовано', E'Запит «{{ type }}» ({{ number }}, {{ department }}) скасовано: {{ link }}\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:hr-requests.overdue:inapp')::uuid, 'hr-requests.overdue', 'inapp', 'Запит {{ number }} прострочено', E'Запит «{{ type }}» ({{ number }}, {{ department }}) прострочено за строком виконання: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:hr-requests.overdue:email')::uuid, 'hr-requests.overdue', 'email', 'Запит {{ number }} прострочено', E'Запит «{{ type }}» ({{ number }}, {{ department }}) прострочено за строком виконання: {{ link }}\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

        }
    }
}
