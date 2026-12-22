using Hrm.Platform.Messaging;

namespace Hrm.Modules.HrAdmin.Contracts;

// ---- Кадрові строки, військовий облік і нічна перевірка даних (TDD «hr-deadlines-military», ADR-0017) ----
// Військових даних у цих контрактах немає: лише id, коди й дати. Тексти листів і повідомлень Notifications збирає з кодів.

public static class HrControlFeatureKeys
{
    public const string Deadlines = "hr-deadlines";
    public const string DataCheck = "hr-data-check";
    public const string Military = "hr-military";
    public const string MilitarySync = "hr-military.sync";
    public const string MilitaryManagerNotice = "hr-military.manager-notice";

    /// <summary>Нагадування працівникам повідомляти кадрову службу про зміну облікових даних (ТЗ 3 §19, Q-309).</summary>
    public const string PersonalDataReminder = "hr-personal-data-reminder";
}

public static class HrControlPermissionCodes
{
    public const string DeadlineHandle = "hradmin.deadline.handle";
    public const string DeadlineNotice = "hradmin.deadline.notice";
    public const string DataCheckHandle = "hradmin.data-check.handle";
    public const string DataCheckPay = "hradmin.data-check.pay";
    public const string DataCheckRun = "hradmin.data-check.run";
    public const string MilitaryRead = "hradmin.military.read";
    public const string MilitaryHandle = "hradmin.military.handle";
    public const string MilitaryImport = "hradmin.military.import";
    public const string MilitaryEscalation = "hradmin.military.escalation";
}

/// <summary>Область строку: трудові відносини чи (окремий режим доступу) бронювання військового обліку.</summary>
public static class DeadlineAreas
{
    public const string Employment = "employment";
    public const string Military = "military";
}

/// <summary>Адресати кроку строку (коди, а не люди): їх вирішує HR Admin й зберігає в кроці.</summary>
public static class DeadlineAudiences
{
    public const string Hr = "hr";
    public const string Manager = "manager";
    public const string Cnb = "cnb";

    // Ланцюжок бронювання (БВ-7): код дії — і код адресата.
    public const string MilitaryTask = "task";
    public const string MilitaryRepeat = "repeat";
    public const string MilitaryManager = "manager";
    public const string MilitaryLead = "lead";
    public const string MilitaryExpired = "expired";
}

/// <summary>Області задач: строки, військовий облік, помилки даних.</summary>
public static class ControlAreas
{
    public const string Deadline = "deadline";
    public const string Military = "military";
    public const string Data = "data";
}

/// <summary>
/// Крок строку записано (ідемпотентно за (строк, поріг)). <see cref="Audiences"/> — коди адресатів, <see cref="Threshold"/> — найменший з
/// порогів, що спрацювали (решта «наздогнані» одним кроком). Адресатів і тексти Notifications бере через <see cref="IHrControlNoticeDirectory"/>.
/// Для <c>area = military</c> подія несе лише id, поріг і коди адресатів: <see cref="Kind"/> і <see cref="DueOn"/> — <c>null</c> (дата кінця
/// бронювання — військові дані, вона не потрапляє в outbox; Notifications бере дату через довідник у момент доставки).
/// </summary>
[IntegrationEvent("hr-deadlines.step-reached")]
public sealed record HrDeadlineStepReached(
    Guid DeadlineId, string Area, string? Kind, int Threshold, IReadOnlyList<string> Audiences, Guid? DepartmentId, DateOnly? DueOn) : IIntegrationEvent;

/// <summary>Нова задача нічної перевірки даних: з подій Notifications збирає ранковий дайджест (одне повідомлення на користувача й добу).</summary>
[IntegrationEvent("hr-control.task-opened")]
public sealed record HrControlTaskOpened(Guid TaskId, string Area, string Kind, Guid? DepartmentId) : IIntegrationEvent;

/// <summary>
/// Подія військового обліку стала задачею: повідомляється військово-обліковий стіл області. Лише id задачі: вид (мобілізація, демобілізація…)
/// розкриває статус служби, тож у outbox його немає; нейтральну назву Notifications бере через <see cref="IHrControlNoticeDirectory.GetTask"/>.
/// </summary>
[IntegrationEvent("hr-military.event")]
public sealed record HrMilitaryEvent(Guid TaskId) : IIntegrationEvent;

/// <summary>Ретенція видалила задачі й строки: Notifications видаляє їхні повідомлення й листи (ключі містять id).</summary>
[IntegrationEvent("hr-control.purged")]
public sealed record HrControlPurged(IReadOnlyList<Guid> TaskIds, IReadOnlyList<Guid> DeadlineIds) : IIntegrationEvent;

/// <summary>Працівнику час нагадати про зміну облікових даних (після прийому або річниця). Лише id: адресата Notifications бере через довідник.</summary>
[IntegrationEvent("hr-control.personal-data-reminder")]
public sealed record PersonalDataReminderDue(Guid ReminderId) : IIntegrationEvent;

/// <summary>Кому надіслати нагадування: активний обліковий запис (застосунок і лист) або робочий email особи без облікового запису.</summary>
public sealed record PersonalDataReminderRecipient(Guid? UserId, string? Email);

/// <summary>
/// Дані кроку для повідомлень: вид, підрозділ, дата й посилання; адресати — id користувачів за кодом адресата. Без ПІБ, статусу й реквізитів.
/// </summary>
public sealed record HrControlStepNotice(
    Guid DeadlineId, string Area, string Kind, string KindName, string DepartmentName, DateOnly DueOn, int DaysLeft,
    IReadOnlyDictionary<string, IReadOnlyList<Guid>> RecipientsByAudience, IReadOnlyDictionary<string, string> LinkByAudience);

/// <summary>Дані задачі для повідомлень: вид (код), підрозділ, посилання й адресати (id користувачів).</summary>
public sealed record HrControlTaskNotice(
    Guid TaskId, string Area, string Kind, string KindName, string DepartmentName, string Link, IReadOnlyList<Guid> Recipients);

public interface IHrControlNoticeDirectory
{
    Task<HrControlStepNotice?> GetStep(Guid deadlineId, int threshold, CancellationToken ct = default);

    Task<HrControlTaskNotice?> GetTask(Guid taskId, CancellationToken ct = default);

    /// <summary>Адресат нагадування про облікові дані; null — нагадування немає, особа вже не працює або написати їй нікуди.</summary>
    Task<PersonalDataReminderRecipient?> GetPersonalDataReminder(Guid reminderId, CancellationToken ct = default);

    /// <summary>Скільки задач даних з'явилось за добу <paramref name="day"/> і видимих користувачу (для ранкового дайджесту).</summary>
    Task<int> CountOpenedTasks(Guid userId, DateOnly day, CancellationToken ct = default);
}

/// <summary>Службові операції HR Admin для Worker: джоби строків, перевірки даних, військового обліку й ретенції. Кожна сама перевіряє тогли.</summary>
public interface IHrControlJobs
{
    /// <summary><c>hr-deadlines-daily</c>: фази строків, військових строків і подій; ранковий дайджест. Повертає кількість змін.</summary>
    Task<int> RunDeadlines(CancellationToken ct = default);

    /// <summary><c>hr-data-check-nightly</c>: правила БВ-11. <paramref name="manual"/> — запуск кнопкою «Перевірити зараз».</summary>
    Task<int> RunDataCheck(bool manual = false, CancellationToken ct = default);

    /// <summary><c>hr-military-sync</c>: знімок через адаптер з конфігурації (заглушка у Local, CI, Testing).</summary>
    Task<int> RunMilitarySync(CancellationToken ct = default);

    /// <summary><c>hr-control-retention</c>: ретенція (працює й з вимкненими тоглами).</summary>
    Task<int> RunRetention(CancellationToken ct = default);
}
