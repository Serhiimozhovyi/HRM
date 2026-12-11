using System.Globalization;
using Hrm.Platform.Domain;

namespace Hrm.Modules.Veterans.Domain;

/// <summary>Правила супроводу без БД і HTTP: переходи, обов'язкові поля, вибір одержувача й крок нагадування.</summary>
public static class VeteranRules
{
    public const int TitleMax = 120;
    public const int ActionTextMax = 300;
    public const int LabelMax = 80;
    public const int NoteMax = 2000;
    public const int EmailMax = 254;

    public static bool IsOpen(string status) => RequestStatuses.Open.Contains(status);

    /// <summary>
    /// Переходи статусів запиту: <c>new</c> → будь-який; <c>in_progress</c> ↔ <c>waiting</c>; з обох — у <c>done</c> чи <c>cancelled</c>.
    /// <c>done</c> і <c>cancelled</c> кінцеві, повернутися в <c>new</c> не можна.
    /// </summary>
    public static bool CanMove(string from, string to) => (from, to) switch
    {
        (RequestStatuses.New, RequestStatuses.InProgress or RequestStatuses.Waiting or RequestStatuses.Done or RequestStatuses.Cancelled) => true,
        (RequestStatuses.InProgress, RequestStatuses.Waiting or RequestStatuses.Done or RequestStatuses.Cancelled) => true,
        (RequestStatuses.Waiting, RequestStatuses.InProgress or RequestStatuses.Done or RequestStatuses.Cancelled) => true,
        _ => false
    };

    /// <summary>
    /// Підсумок запиту при зміні статусу: <c>done</c> вимагає <c>outcome</c> (422 <c>validation</c>), <c>cancelled</c> без підсумку дає
    /// <c>withdrawn</c>, решта статусів підсумку не мають.
    /// </summary>
    public static string? OutcomeFor(string to, string? outcome)
    {
        outcome = string.IsNullOrWhiteSpace(outcome) ? null : outcome.Trim();
        if (outcome is not null && !RequestOutcomes.All.Contains(outcome)) throw Invalid("Невідомий підсумок запиту.");
        return to switch
        {
            RequestStatuses.Done => outcome ?? throw Invalid("Для завершеного запиту вкажіть підсумок."),
            RequestStatuses.Cancelled => outcome ?? RequestOutcomes.Withdrawn,
            _ => null
        };
    }

    /// <summary>Нагадування отримує виконавець-користувач; для текстової ролі (без повідомлення, Q-59) — координатор картки.</summary>
    public static Guid ReminderRecipient(Guid? assigneeUserId, Guid coordinatorUserId) => assigneeUserId ?? coordinatorUserId;

    /// <summary>
    /// Крок нагадування про наступну дію на день <paramref name="today"/>: <c>due</c> — у день строку, <c>overdue</c> — наступного дня після строку
    /// (один раз), інакше <c>null</c>.
    /// </summary>
    public static string? ActionReminderKind(DateOnly dueOn, DateOnly today) =>
        dueOn == today ? ReminderKinds.Due : dueOn.AddDays(1) == today ? ReminderKinds.Overdue : null;

    /// <summary>Нагадування про зустріч: від дня <paramref name="days"/> до зустрічі й до самого дня зустрічі; кожну дату зустрічі — один раз.</summary>
    public static bool MeetingReminderDue(DateOnly meetingOn, DateOnly today, int days) => meetingOn >= today && meetingOn <= today.AddDays(Math.Max(0, days));

    public static bool IsOverdue(DateOnly? dueOn, DateOnly today) => dueOn is { } d && d < today;

    /// <summary>Код картки з пошукового рядка: <c>17</c>, <c>В-017</c>, <c>B-17</c>; інакше <c>null</c> (пошук лише за кодом, не за ПІБ).</summary>
    public static long? ParseCode(string? q)
    {
        if (string.IsNullOrWhiteSpace(q)) return null;
        var s = q.Trim().TrimStart('В', 'в', 'B', 'b', 'V', 'v').TrimStart('-', ' ', '–', '—', '№', '#');
        return s.Length is > 0 and <= 12 && s.All(char.IsAsciiDigit) && long.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var code) ? code : null;
    }

    public static bool LooksLikeEmail(string value)
    {
        var at = value.IndexOf('@');
        return value.Length <= EmailMax && at > 0 && at == value.LastIndexOf('@') && value.IndexOf('.', at) > at + 1 && !value.EndsWith('.') && !value.Any(char.IsWhiteSpace);
    }

    public static AppException Invalid(string message) => new("validation", message);

    public static string Required(string? value, int max, string what)
    {
        var v = value?.Trim() ?? "";
        if (v.Length == 0) throw Invalid($"{what}: поле обов'язкове.");
        if (v.Length > max) throw Invalid($"{what}: не більше {max} символів.");
        return v;
    }

    public static string OneOf(string? value, IReadOnlyList<string> allowed, string what)
    {
        var v = value?.Trim() ?? "";
        return allowed.Contains(v) ? v : throw Invalid($"{what}: невідоме значення.");
    }
}
