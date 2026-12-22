using Hrm.Modules.AiTasks.Contracts;
using Hrm.Modules.Notifications.Domain;
using Hrm.Modules.Notifications.Infrastructure;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Messaging;
using Hrm.Platform.Realtime;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Notifications.Application;

/// <summary>
/// AI-задачу завершено: повідомлення автору в застосунку з посиланням на екран. Без імені кандидата в тексті; текст помилки
/// агента не показується, лише загальне «AI не відповів».
/// </summary>
internal sealed class AiTaskFinishedHandler(NotificationsDbContext db, IInterviewNoticeDirectory interviews, IRealtimePublisher realtime) : IIntegrationEventHandler<AiTaskFinished>
{
    public async Task Handle(AiTaskFinished evt, CancellationToken ct)
    {
        if (evt.RequestedBy is not { } user || evt.Status == AiTaskStatuses.Cancelled) return;
        var dedupe = $"ai.task-finished:{evt.TaskId}";
        if (await db.InboxItems.AnyAsync(i => i.UserId == user && i.DedupeKey == dedupe, ct)) return;

        var (title, body) = evt.Status == AiTaskStatuses.Completed ? Success(evt.Type) : Failure();
        db.InboxItems.Add(new InboxItem(user, title, body, await LinkFor(evt, ct), dedupe));
        await InboxSaver.Save(db, realtime, ct);
    }

    private static (string Title, string Body) Success(string type) => type switch
    {
        "recruiting.resume-parse" => ("Резюме розібрано — перевірте пропозицію", "AI підготував пропозицію за резюме: прийміть, виправте чи відхиліть кожне поле."),
        "recruiting.shortlist" => ("AI short list готовий — перегляньте рейтинг", "AI підготував рейтинг кандидатів: рішення щодо short list ухвалюєте ви."),
        "recruiting.interview-questions" => ("Питання до інтерв'ю готові — перегляньте", "AI підготував набір питань і критеріїв: відредагуйте й збережіть."),
        "recruiting.interview-review" => ("Огляд співбесіди готовий — перегляньте", "AI підготував огляд за розшифровкою. Це підказка: оцінку й рішення вносите ви."),
        "veterans.monitoring" => ("Моніторинг джерел завершено — перегляньте чернетки", "AI переглянув офіційні джерела: чернетки дописів публікуються лише після вашого погодження."),
        _ => ("AI-задачу виконано", "Результат готовий до перегляду.")
    };

    private static (string Title, string Body) Failure() =>
        ("AI не відповів — заповніть вручну або повторіть", "AI-задачу не виконано. Заповніть дані вручну або повторіть запуск.");

    private async Task<string?> LinkFor(AiTaskFinished evt, CancellationToken ct) => evt.SubjectType switch
    {
        "candidate" => $"/recruiting/candidates/{evt.SubjectId}",
        "vacancy" => $"/recruiting/vacancies/{evt.SubjectId}",
        "application" => $"/recruiting/applications/{evt.SubjectId}",
        "interview" => await interviews.Get(evt.SubjectId, ct) is { } i ? $"/recruiting/applications/{i.ApplicationId}" : null,
        "veterans_monitoring_run" => "/veterans/posts",
        _ => null
    };
}
