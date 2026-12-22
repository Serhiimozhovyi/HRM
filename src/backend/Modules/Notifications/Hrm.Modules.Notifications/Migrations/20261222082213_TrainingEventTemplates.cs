using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class TrainingEventTemplates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Розвиток персоналу, зріз 3 (ТЗ 8, БВ-14), PR 4: заходи обов'язкового навчання. Без ПІБ, назви групи й причини скасування.
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.event-reminder:inapp')::uuid, 'development.event-reminder', 'inapp', 'Нагадування про навчання', '«{{ course }}» — {{ date }} о {{ time }}. Місце: {{ place }}. Посилання: {{ link_text }}. Моє навчання: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.event-reminder:email')::uuid, 'development.event-reminder', 'email', 'Нагадування про навчання', E'«{{ course }}» — {{ date }} о {{ time }}. Місце: {{ place }}. Посилання: {{ link_text }}. Моє навчання: {{ link }}\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.event-reminder-lead:inapp')::uuid, 'development.event-reminder-lead', 'inapp', 'Захід, за який ви відповідаєте', '«{{ course }}» — {{ date }} о {{ time }}. Місце: {{ place }}. Посилання: {{ link_text }}. Учасників: {{ count }}, без облікового запису: {{ no_account }} — їх треба попередити особисто. Захід і список: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.event-reminder-lead:email')::uuid, 'development.event-reminder-lead', 'email', 'Захід, за який ви відповідаєте', E'«{{ course }}» — {{ date }} о {{ time }}. Місце: {{ place }}. Посилання: {{ link_text }}. Учасників: {{ count }}, без облікового запису: {{ no_account }} — їх треба попередити особисто. Захід і список: {{ link }}\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.event-rescheduled:inapp')::uuid, 'development.event-rescheduled', 'inapp', 'Навчання перенесено', 'Нова дата: «{{ course }}» — {{ date }} о {{ time }}. Місце: {{ place }}. Посилання: {{ link_text }}. Докладніше: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.event-rescheduled:email')::uuid, 'development.event-rescheduled', 'email', 'Навчання перенесено', E'Нова дата: «{{ course }}» — {{ date }} о {{ time }}. Місце: {{ place }}. Посилання: {{ link_text }}. Докладніше: {{ link }}\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.event-cancelled:inapp')::uuid, 'development.event-cancelled', 'inapp', 'Навчання скасовано', 'Скасовано: «{{ course }}», {{ date }} о {{ time }}. Докладніше: {{ link }}', now()) on conflict (code, channel) do nothing;");
            migrationBuilder.Sql(@"insert into notify.template (id, code, channel, subject, body, created_at) values (md5('notify.template:development.event-cancelled:email')::uuid, 'development.event-cancelled', 'email', 'Навчання скасовано', E'Скасовано: «{{ course }}», {{ date }} о {{ time }}. Докладніше: {{ link }}\n\nЦей лист сформовано автоматично.', now()) on conflict (code, channel) do nothing;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"delete from notify.template where code in ('development.event-reminder', 'development.event-reminder-lead', 'development.event-rescheduled', 'development.event-cancelled');");
        }
    }
}
