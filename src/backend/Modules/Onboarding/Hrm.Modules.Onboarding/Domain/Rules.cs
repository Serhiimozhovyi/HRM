using Hrm.Modules.Onboarding.Contracts;

namespace Hrm.Modules.Onboarding.Domain;

/// <summary>Ключ шаблону для вибору найточнішого: посада, підрозділ (діє на піддерево), «за замовчуванням».</summary>
public sealed record TemplateKey(Guid Id, Guid? PositionId, Guid? DepartmentId, bool IsDefault, string Process = TemplateProcesses.Onboarding);

/// <summary>
/// Вибір чек-листа: «посада + підрозділ» → «посада» → «підрозділ» → «за замовчуванням». Шаблон підрозділу діє на його
/// піддерево: з кількох підходящих перемагає шаблон найближчого до справи підрозділу.
/// </summary>
public static class TemplateSelector
{
    /// <param name="templates">Лише активні шаблони.</param>
    /// <param name="positionId">Посада справи (null, якщо невідома).</param>
    /// <param name="departmentChain">Підрозділ справи й усі батьківські від кореня до самого підрозділу (як GetAncestors).</param>
    /// <param name="process">Процес справи: шаблони іншого процесу ніколи не вибираються (прийом і звільнення мають власні «за замовчуванням»).</param>
    public static Guid? Select(
        IEnumerable<TemplateKey> templates, Guid? positionId, IReadOnlyList<Guid> departmentChain, string process = TemplateProcesses.Onboarding)
    {
        var list = templates.Where(t => t.Process == process).ToList();
        // Позиція в ланцюзі: більший індекс — ближче до підрозділу справи.
        int Depth(Guid? department) => department is { } d ? departmentChain.ToList().IndexOf(d) : -1;

        if (positionId is { } position)
        {
            var both = list.Where(t => !t.IsDefault && t.PositionId == position && t.DepartmentId is not null && Depth(t.DepartmentId) >= 0)
                .OrderByDescending(t => Depth(t.DepartmentId)).FirstOrDefault();
            if (both is not null) return both.Id;
            var byPosition = list.FirstOrDefault(t => !t.IsDefault && t.PositionId == position && t.DepartmentId is null);
            if (byPosition is not null) return byPosition.Id;
        }
        var byDepartment = list.Where(t => !t.IsDefault && t.PositionId is null && t.DepartmentId is not null && Depth(t.DepartmentId) >= 0)
            .OrderByDescending(t => Depth(t.DepartmentId)).FirstOrDefault();
        if (byDepartment is not null) return byDepartment.Id;
        return list.FirstOrDefault(t => t.IsDefault)?.Id;
    }
}

/// <summary>Строки в календарних днях за Києвом: від дати виходу, день виходу — день 1.</summary>
public static class Deadlines
{
    public static DateOnly TaskDue(DateOnly start, int offsetDays) => start.AddDays(offsetDays);

    /// <summary>Останній день випробувального терміну: початок + тривалість − 1 (день виходу — перший).</summary>
    public static DateOnly ProbationEnd(DateOnly start, int days) => start.AddDays(Math.Max(1, days) - 1);

    /// <summary>
    /// Кінець за умовами оферу: місяці календарні (3 міс. з 11.01 — до 10.04), не довше за найбільший дозволений строк;
    /// 0 — без випробування (<c>null</c>); не вказано — типова тривалість.
    /// </summary>
    public static DateOnly? ProbationEnd(DateOnly start, int? months, int defaultDays, int maxDays)
    {
        if (months is null) return ProbationEnd(start, defaultDays);
        if (months <= 0) return null;
        var end = start.AddMonths(months.Value).AddDays(-1);
        var max = ProbationEnd(start, maxDays);
        return end > max ? max : end;
    }

    /// <summary>Контрольна точка «день N»: день виходу — день 1.</summary>
    public static DateOnly CheckpointDue(DateOnly start, int day) => start.AddDays(day - 1);

    public static int DayNumber(DateOnly start, DateOnly today) => today.DayNumber - start.DayNumber + 1;
}

public static class ProbationRules
{
    /// <summary>null, якщо продовження допустиме; інакше текст помилки (українською).</summary>
    public static string? ValidateExtension(DateOnly start, DateOnly currentEnd, DateOnly newEnd, int maxDays)
    {
        if (newEnd <= currentEnd) return "Нова дата кінця випробувального терміну має бути пізнішою за поточну.";
        if (Deadlines.DayNumber(start, newEnd) > maxDays)
            return $"Випробувальний термін не може тривати довше за {maxDays} днів від дати виходу.";
        return null;
    }
}

public static class CheckpointRules
{
    /// <summary>Точка закрита, коли всі її анкети заповнені й зустріч (якщо вона передбачена) відбулася.</summary>
    public static bool IsDone(IReadOnlyCollection<string> requiredForms, IReadOnlyCollection<string> submittedForms, bool meetingRequired, bool meetingHeld) =>
        requiredForms.All(submittedForms.Contains) && (!meetingRequired || meetingHeld);

    /// <summary>Статус за датами: scheduled → due у свій день → missed, коли мине grace днів.</summary>
    public static string StatusFor(string current, DateOnly due, DateOnly today, int graceDays)
    {
        if (current is CheckpointStatuses.Done) return current;
        if (today > due.AddDays(graceDays)) return CheckpointStatuses.Missed;
        if (today >= due) return CheckpointStatuses.Due;
        return CheckpointStatuses.Scheduled;
    }
}

public static class CheckpointStatuses
{
    public const string Scheduled = "scheduled";
    public const string Due = "due";
    public const string Done = "done";
    public const string Missed = "missed";
}

public static class TaskStatuses
{
    public const string PendingApproval = "pending_approval";
    public const string Open = "open";
    public const string Rejected = "rejected";
    public const string Done = "done";
    public const string NotNeeded = "not_needed";
    public const string Cancelled = "cancelled";

    /// <summary>Незавершені: ще можуть бути закриті, скасовані або прострочені (open — лише виконувані).</summary>
    public static readonly IReadOnlyList<string> Unfinished = [PendingApproval, Open];
}

public static class Phases
{
    public const string Preboarding = "preboarding";
    public const string FirstDay = "first_day";
    public const string Probation = "probation";

    public static readonly IReadOnlyList<string> All = [Preboarding, FirstDay, Probation];
}

public static class ExitPhases
{
    public const string BeforeLastDay = "before_last_day";
    public const string LastDay = "last_day";
    public const string AfterLastDay = "after_last_day";

    public static readonly IReadOnlyList<string> All = [BeforeLastDay, LastDay, AfterLastDay];
}

public static class Categories
{
    // Категорії звільнення (додаються до наявних).
    public const string AccessRevoke = "access_revoke";
    public const string AssetReturn = "asset_return";
    public const string Handover = "handover";
    public const string Settlement = "settlement";
    public const string ExitInterview = "exit_interview";

    public const string Account = "account";
    public const string Access = "access";
    public const string Equipment = "equipment";
    public const string Workplace = "workplace";
    public const string HrDocument = "hr_document";
    public const string Meeting = "meeting";
    public const string Learning = "learning";
    public const string Other = "other";

    public static readonly IReadOnlyList<string> All = [Account, Access, Equipment, Workplace, HrDocument, Meeting, Learning, Other];

    /// <summary>Категорії матриці доступів (екран 02).</summary>
    public static readonly IReadOnlyList<string> Matrix = [Account, Access, Equipment, Workplace];

    /// <summary>Категорії пунктів шаблону звільнення: наявні плюс нові.</summary>
    public static readonly IReadOnlyList<string> Exit = [.. All, AccessRevoke, AssetReturn, Handover, Settlement, ExitInterview];
}

public static class CaseSources
{
    public const string Recruiting = "recruiting";
    public const string Manual = "manual";
}

public static class Respondents
{
    public const string Employee = "employee";
    public const string Manager = "manager";
    public const string Mentor = "mentor";

    /// <summary>Респондент анкети звільнення — працівник, що звільняється.</summary>
    public const string Leaver = "leaver";

    public static readonly IReadOnlyList<string> All = [Employee, Manager, Mentor];
}

public static class QuestionTypes
{
    public const string Scale5 = "scale5";
    public const string Text = "text";
    public const string YesNo = "yes_no";

    /// <summary>Вибір причини з довідника <c>reason_definition</c> (анкети звільнення).</summary>
    public const string Reason = "reason";
}
