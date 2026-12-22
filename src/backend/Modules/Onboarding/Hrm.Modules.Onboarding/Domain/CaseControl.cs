using System.Linq.Expressions;
using Hrm.Modules.Onboarding.Contracts;

namespace Hrm.Modules.Onboarding.Domain;

/// <summary>Правила зведення «Контроль справ»: крок, відповідальний, брак документа.</summary>
public static class CaseControl
{
    /// <summary>
    /// Документа ще немає: виконаний пункт (<see cref="ChecklistTask.DocumentMissing"/>) або незакритий. Передати документи в особову справу з таким
    /// пунктом не можна.
    /// </summary>
    public static readonly Expression<Func<ExitTask, bool>> ExitDocumentMissing = t =>
        t.DocumentRequired && t.FileId == null && !t.PaperOriginal
        && ((t.Status == TaskStatuses.Done && t.DoneBy != null) || t.Status == TaskStatuses.Open || t.Status == TaskStatuses.PendingApproval);

    /// <summary>Найближчий за строком незакритий пункт; без строку — наприкінці, далі порядок плану.</summary>
    public static ChecklistTask? NextStep(IEnumerable<ChecklistTask> tasks) =>
        tasks.Where(t => t.IsUnfinished).OrderBy(t => t.DueDate ?? DateOnly.MaxValue).ThenBy(t => t.SortOrder).ThenBy(t => t.Id).FirstOrDefault();

    /// <summary>Хто має діяти: для пункту на погодженні — керівник справи або (без керівника) кадровик, інакше виконавець пункту.</summary>
    public static (string Kind, string? Role, Guid? UserId) Responsible(ChecklistTask step, Guid? managerUserId) =>
        step.Status != TaskStatuses.PendingApproval ? (step.AssigneeKind, step.AssigneeRole, step.AssigneeUserId)
        : managerUserId is { } manager ? (AssigneeKinds.Manager, null, manager)
        : (AssigneeKinds.Role, "hr_admin", null);
}
