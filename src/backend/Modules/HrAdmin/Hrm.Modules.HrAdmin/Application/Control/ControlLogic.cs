using Hrm.Modules.HrAdmin.Domain;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.Org.Contracts;

namespace Hrm.Modules.HrAdmin.Application;

/// <summary>Результат планування кроку строку: найменший поріг, що спрацював (<see cref="Sent"/>), наздогнані пороги й об'єднані адресати.</summary>
public sealed record StepPlan(int Sent, IReadOnlyList<int> Skipped, IReadOnlyList<string> Audiences);

/// <summary>
/// Чиста логіка порогів (TDD «Рушій строків»): які кроки спрацювали на день <c>today</c> (за Києвом). Якщо їх кілька (строк з'явився пізно або джоба не
/// працювала), наздоганяємо одним кроком: записується найменший поріг, решта — <c>skipped</c>, адресати — об'єднання. Крок із ознакою
/// «строк минув» спрацьовує, коли <c>daysLeft &lt; 0</c> і задача відкрита.
/// </summary>
public static class DeadlinePlanner
{
    public static StepPlan? Plan(DateOnly today, DateOnly dueOn, IReadOnlyList<ChainStep> chain, IReadOnlySet<int> done, bool taskOpen)
    {
        var daysLeft = dueOn.DayNumber - today.DayNumber;
        var reached = chain.Where(s => !done.Contains(s.Threshold)
            && (s.RequiresOverdue ? daysLeft < 0 && taskOpen : s.Threshold >= daysLeft)).ToList();
        if (reached.Count == 0) return null;
        var sent = reached.MinBy(s => s.Threshold)!;
        var audiences = reached.SelectMany(s => s.Audiences).Distinct().ToList();
        return new StepPlan(sent.Threshold, reached.Where(s => s != sent).Select(s => s.Threshold).ToList(), audiences);
    }

    public static int DaysLeft(DateOnly today, DateOnly dueOn) => dueOn.DayNumber - today.DayNumber;
}

/// <summary>Знахідка правила нічної перевірки (одна задача на знахідку).</summary>
public sealed record Finding(
    string Kind, string SubjectKey, string Permission, Guid? DepartmentId, Guid? PersonId = null, Guid? EmploymentId = null, Guid? MilitaryRecordId = null,
    string Area = ControlAreas.Data, DateOnly? DueOn = null);

public sealed record LiveTask(Guid Id, string SubjectKey, string Status);
public sealed record DoneTask(Guid Id, string SubjectKey);

public abstract record TaskOp
{
    public sealed record Open(Finding Finding) : TaskOp;
    public sealed record Touch(Guid TaskId, Finding Finding) : TaskOp;
    public sealed record Reopen(Guid TaskId, Finding Finding) : TaskOp;
    public sealed record AutoClose(Guid TaskId, string Resolution) : TaskOp;
}

/// <summary>
/// Цикл задачі за знахідкою (TDD «Нічна перевірка даних»): вперше — <c>open</c>; знайдено знову — <c>last_seen</c>; не знайдено — <c>auto_closed</c>;
/// «не помилка» (<c>dismissed</c>) тримається, поки знахідка існує, а після зникнення закривається, тож нова поява дає нову задачу;
/// «виправлено» (<c>done</c>) відкривається знову, якщо наступна ніч знайде те саме.
/// </summary>
public static class TaskLifecycle
{
    public static IReadOnlyList<TaskOp> Plan(
        IReadOnlyList<Finding> found, IReadOnlyList<LiveTask> live, IReadOnlyList<DoneTask> done, string disappearedResolution = ControlResolutions.NoLongerFound)
    {
        var ops = new List<TaskOp>();
        var liveBy = live.ToDictionary(t => t.SubjectKey, StringComparer.Ordinal);
        var doneBy = done.GroupBy(t => t.SubjectKey, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in found)
        {
            if (!seen.Add(f.SubjectKey)) continue;
            if (liveBy.TryGetValue(f.SubjectKey, out var existing)) ops.Add(new TaskOp.Touch(existing.Id, f));
            else if (doneBy.TryGetValue(f.SubjectKey, out var closed)) ops.Add(new TaskOp.Reopen(closed.Id, f));
            else ops.Add(new TaskOp.Open(f));
        }
        foreach (var t in live.Where(t => !seen.Contains(t.SubjectKey))) ops.Add(new TaskOp.AutoClose(t.Id, disappearedResolution));
        return ops;
    }
}

/// <summary>Правила нічної перевірки (БВ-11): коди, назви, виконавці. Самі правила — чисті функції над фактами нижче.</summary>
public static class DataRules
{
    public const string NoManager = "no-manager";
    public const string ManagerInactive = "manager-inactive";
    public const string NoSalary = "no-salary";
    public const string FteOverLimit = "fte-over-limit";
    public const string StatusEndBeforeStart = "status-end-before-start";
    public const string StatusAbsenceAfterEnd = "status-absence-after-end";
    public const string StatusMobilizedNoAbsence = "status-mobilized-no-absence";
    public const string MilitaryInconsistent = "military-inconsistent";
    public const string ReservationExpired = "reservation-expired";
    public const string MissingHireDate = "missing-hire-date";
    public const string ImportRejected = "import-rejected";
    public const string MaternityReturn = "maternity-return";
    public const string DemobilizedReturn = "demobilized-return";

    public static string KindOf(string rule) => $"data.{rule}";

    public static string? RuleOf(string kind) => kind.StartsWith("data.", StringComparison.Ordinal) ? kind["data.".Length..] : null;

    public sealed record Rule(string Code, string Name, string Permission, bool Military);

    public static readonly IReadOnlyList<Rule> All =
    [
        new(NoManager, "Працівник без керівника", HrControlPermissionCodes.DataCheckHandle, false),
        new(ManagerInactive, "Керівник без чинних трудових відносин", HrControlPermissionCodes.DataCheckHandle, false),
        new(NoSalary, "Немає окладу", HrControlPermissionCodes.DataCheckPay, false),
        new(FteOverLimit, "Сума FTE більша за межу", HrControlPermissionCodes.DataCheckHandle, false),
        new(StatusEndBeforeStart, "Кінець трудових відносин раніше за початок", HrControlPermissionCodes.DataCheckHandle, false),
        new(StatusAbsenceAfterEnd, "Відсутність після завершення трудових відносин", HrControlPermissionCodes.DataCheckHandle, false),
        new(StatusMobilizedNoAbsence, "Облікова подія без відсутності в Org", HrControlPermissionCodes.MilitaryHandle, true),
        new(MilitaryInconsistent, "Суперечливі облікові дані", HrControlPermissionCodes.MilitaryHandle, true),
        new(ReservationExpired, "Строк минув, а запис не змінено", HrControlPermissionCodes.MilitaryHandle, true),
        new(MissingHireDate, "Немає дати прийому", HrControlPermissionCodes.DataCheckHandle, false),
        new(ImportRejected, "Відхилений рядок імпорту", HrControlPermissionCodes.DataCheckHandle, false),
        new(MaternityReturn, "Вихід з декрету: оформити", HrControlPermissionCodes.DataCheckHandle, false),
        new(DemobilizedReturn, "Облікова подія: оформити повернення", HrControlPermissionCodes.MilitaryHandle, true)
    ];

    public static Rule? Find(string code) => All.FirstOrDefault(r => r.Code == code);

    private static Rule R(string code) => All.First(r => r.Code == code);

    private static Finding Of(string rule, string subject, Guid? department, Guid? person = null, Guid? employment = null, Guid? record = null, DateOnly? due = null) =>
        new(KindOf(rule), subject, R(rule).Permission, department, person, employment, record, ControlAreas.Data, due);

    /// <summary>Активні трудові відносини без керівника, коли особа не керівник свого підрозділу.</summary>
    public static IEnumerable<Finding> CheckNoManager(IEnumerable<EmploymentFact> facts, DateOnly today) =>
        facts.Where(f => f.ActiveOn(today) && f.ManagerPersonId is null && !f.IsDepartmentHead)
            .Select(f => Of(NoManager, $"employment:{f.EmploymentId}", f.DepartmentId, f.PersonId, f.EmploymentId));

    /// <summary>Керівник вказаний, але в нього немає активних трудових відносин.</summary>
    public static IEnumerable<Finding> CheckManagerInactive(IEnumerable<EmploymentFact> facts, DateOnly today) =>
        facts.Where(f => f.ActiveOn(today) && f.ManagerPersonId is not null && !f.ManagerActive)
            .Select(f => Of(ManagerInactive, $"employment:{f.EmploymentId}", f.DepartmentId, f.PersonId, f.EmploymentId));

    public static IEnumerable<Finding> CheckNoSalary(IEnumerable<EmploymentFact> facts, DateOnly today) =>
        facts.Where(f => f.ActiveOn(today) && !f.HasSalary)
            .Select(f => Of(NoSalary, $"employment:{f.EmploymentId}", f.DepartmentId, f.PersonId, f.EmploymentId));

    /// <summary>Σ FTE активних трудових відносин особи вища за межу (імпорт відхиляє лише окремий рядок із FTE &gt; 1).</summary>
    public static IEnumerable<Finding> CheckFteOverLimit(IEnumerable<EmploymentFact> facts, DateOnly today, decimal maxFte) =>
        facts.Where(f => f.ActiveOn(today)).GroupBy(f => f.PersonId)
            .Where(g => g.Sum(f => f.Fte) > maxFte)
            .Select(g =>
            {
                var main = g.OrderByDescending(f => f.StartDate).ThenBy(f => f.EmploymentId).First();
                return Of(FteOverLimit, $"person:{g.Key}", main.DepartmentId, g.Key, main.EmploymentId);
            });

    public static IEnumerable<Finding> CheckEndBeforeStart(IEnumerable<EmploymentFact> facts) =>
        facts.Where(f => f.EndDate is { } end && end < f.StartDate)
            .Select(f => Of(StatusEndBeforeStart, $"employment:{f.EmploymentId}", f.DepartmentId, f.PersonId, f.EmploymentId));

    public static IEnumerable<Finding> CheckAbsenceAfterEnd(IEnumerable<AbsenceAfterEnd> facts) =>
        facts.Select(f => Of(StatusAbsenceAfterEnd, $"employment:{f.EmploymentId}", f.DepartmentId, f.PersonId, f.EmploymentId));

    public static IEnumerable<Finding> CheckMissingHireDate(IEnumerable<ImportRejectionFact> rejections) =>
        rejections.Where(r => r.Code == RejectionCodeMissingHireDate)
            .Select(r => Of(MissingHireDate, $"rejection:{r.Source}:{r.Key}", r.DepartmentId));

    public static IEnumerable<Finding> CheckImportRejected(IEnumerable<ImportRejectionFact> rejections) =>
        rejections.Where(r => r.Code != RejectionCodeMissingHireDate)
            .Select(r => Of(ImportRejected, $"rejection:{r.Source}:{r.Key}", r.DepartmentId));

    public const string RejectionCodeMissingHireDate = "missing_hire_date";

    /// <summary>Підтверджена декретна відсутність закінчилась у вікні, особа активна: подію «вихід» кадровик оформлює поза HRM.</summary>
    public static IEnumerable<Finding> CheckMaternityReturn(IEnumerable<MaternityReturn> returns) =>
        returns.Select(r => Of(MaternityReturn, $"person:{r.PersonId}", r.DepartmentId, r.PersonId, r.EmploymentId, due: r.EndDate.AddDays(1)));

    // ---- Військові правила: працюють над копією запису (без реквізитів) і фактами Org ----

    /// <summary>Копія запису військового обліку без реквізитів (ТЦК, номер рішення), для правил.</summary>
    public sealed record MilitaryFact(
        Guid RecordId, Guid PersonId, Guid? DepartmentId, string RegistrationStatus, string ServiceStatus, bool Reserved, DateOnly? ReservedUntil,
        DateOnly? MobilizedOn, DateOnly? DemobilizedOn);

    public static IEnumerable<Finding> CheckMobilizedNoAbsence(
        IEnumerable<MilitaryFact> records, IReadOnlySet<Guid> activePersons, IReadOnlySet<Guid> absentPersons) =>
        records.Where(r => r.ServiceStatus == ServiceStatusMobilized && activePersons.Contains(r.PersonId) && !absentPersons.Contains(r.PersonId))
            .Select(r => Of(StatusMobilizedNoAbsence, $"military_record:{r.RecordId}", r.DepartmentId, r.PersonId, null, r.RecordId));

    public const string ServiceStatusMobilized = "mobilized";
    public const string RegistrationNotRegistered = "not_registered";
    public const string RegistrationRemoved = "removed";

    public static IEnumerable<Finding> CheckMilitaryInconsistent(IEnumerable<MilitaryFact> records) =>
        records.Where(r => (r.Reserved && r.RegistrationStatus is RegistrationNotRegistered or RegistrationRemoved)
                           || (r.Reserved && r.ServiceStatus == ServiceStatusMobilized)
                           || (r.DemobilizedOn is { } d && r.MobilizedOn is { } m && d < m))
            .Select(r => Of(MilitaryInconsistent, $"military_record:{r.RecordId}", r.DepartmentId, r.PersonId, null, r.RecordId));

    /// <summary>Броня вже минула (з пільговими днями), а відкритої задачі на запис немає: кадровик закрив її, а 1С досі показує стару дату.</summary>
    public static IEnumerable<Finding> CheckReservationExpired(
        IEnumerable<MilitaryFact> records, DateOnly today, int graceDays, IReadOnlySet<Guid> recordsWithOpenTask) =>
        records.Where(r => r.Reserved && r.ReservedUntil is { } until && until < today.AddDays(-graceDays) && !recordsWithOpenTask.Contains(r.RecordId))
            .Select(r => Of(ReservationExpired, $"military_record:{r.RecordId}", r.DepartmentId, r.PersonId, null, r.RecordId, r.ReservedUntil));

    /// <summary>
    /// Демобілізація в межах вікна, особа активна: задача повернення. Записи, для яких імпорт уже поставив задачу <c>military.demobilized</c>
    /// (<paramref name="recordsWithImportTask"/>, будь-який стан), пропускаються: одна подія — одна задача.
    /// </summary>
    public static IEnumerable<Finding> CheckDemobilizedReturn(
        IEnumerable<MilitaryFact> records, DateOnly today, int lookbackDays, IReadOnlySet<Guid> activePersons, IReadOnlySet<Guid> recordsWithImportTask) =>
        records.Where(r => r.DemobilizedOn is { } d && d >= today.AddDays(-lookbackDays) && d <= today && activePersons.Contains(r.PersonId)
                           && !recordsWithImportTask.Contains(r.RecordId))
            .Select(r => Of(DemobilizedReturn, $"military_record:{r.RecordId}", r.DepartmentId, r.PersonId, null, r.RecordId));
}
