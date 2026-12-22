using Hrm.Platform.Domain;

namespace Hrm.Modules.Development.Domain;

// Зріз 3 (ТЗ 8, TDD mandatory-training-cycle): обов'язкове навчання — потреба, заходи (групи), учасники, інструктажі, нагадування, місячний звіт.
// PR 1 створює лише таблиці; поведінку додають PR 2–6. ПІБ тут не зберігаються — лише id осіб і підрозділів Org.

public static class NeedCalcStatuses
{
    public const string Running = "running";
    public const string Done = "done";
    public const string Failed = "failed";
}

public static class NeedFailReasons
{
    public const string Error = "error";
    public const string Timeout = "timeout";
    public const string AttemptsExceeded = "attempts_exceeded";
}

public static class TrainingEventStatuses
{
    public const string Planned = "planned";
    public const string InProgress = "in_progress";
    public const string Done = "done";
    public const string Cancelled = "cancelled";
}

public static class EventReminderSteps
{
    public const string D7 = "d7";
    public const string D1 = "d1";
    public const string H1 = "h1";
    public const string Rescheduled = "rescheduled";
    public const string Cancelled = "cancelled";

    /// <summary>Прохання оцінити проведений захід (БВ-3): раз на людину й захід, тож версія завжди <see cref="RateVersion"/>, а не кількість перенесень.</summary>
    public const string Rate = "rate";
    public const int RateVersion = -1;
}

/// <summary>Розрахунок річної потреби (PR 2). <c>CourseId</c> null — усі обов'язкові види.</summary>
public sealed class NeedCalc : Entity
{
    public int Year { get; private set; }
    public Guid? CourseId { get; private set; }
    public DateTimeOffset? CalculatedAt { get; private set; }
    public Guid ByUserId { get; private set; }
    public string Status { get; private set; } = NeedCalcStatuses.Running;

    /// <summary>Скільки разів розрахунок брали в роботу (рахується до початку, тож і перерваний збоєм воркера спроба враховується).</summary>
    public int Attempts { get; private set; }

    public DateTimeOffset? StartedAt { get; private set; }

    /// <summary>Чому розрахунок завершився <c>failed</c>: <c>error</c>, <c>timeout</c>, <c>attempts_exceeded</c>.</summary>
    public string? FailReason { get; private set; }

    private NeedCalc() { }

    public const int MaxAttempts = 3;
    public static readonly TimeSpan Timeout = TimeSpan.FromHours(1);

    /// <summary>Береться в роботу: нова спроба й час початку.</summary>
    public void Begin(DateTimeOffset now)
    {
        Attempts++;
        StartedAt = now;
    }

    /// <summary>Спроби вичерпано або останній початок давно минув без завершення (воркер впав чи завис).</summary>
    public string? StaleReason(DateTimeOffset now) =>
        Attempts >= MaxAttempts ? NeedFailReasons.AttemptsExceeded : StartedAt is { } at && now - at > Timeout ? NeedFailReasons.Timeout : null;

    /// <summary>Запит на розрахунок: стоїть у черзі зі статусом <c>running</c>, поки його не підхопить джоба <c>development-need</c>.</summary>
    public static NeedCalc Request(int year, Guid? courseId, Guid byUserId) => new() { Year = year, CourseId = courseId, ByUserId = byUserId };

    public void Finish(DateTimeOffset now)
    {
        Status = NeedCalcStatuses.Done;
        CalculatedAt = now;
    }

    public void Fail(DateTimeOffset now, string reason)
    {
        Status = NeedCalcStatuses.Failed;
        CalculatedAt = now;
        FailReason = reason;
    }
}

public sealed class NeedRow : Entity
{
    public Guid CalcId { get; private set; }
    public Guid CourseId { get; private set; }
    public Guid EnterpriseId { get; private set; }
    public int PeopleCount { get; private set; }
    public int CoveredCount { get; private set; }
    public int ValidCount { get; private set; }

    private NeedRow() { }

    /// <summary><c>CoveredCount</c> — охоплені правилом; <c>ValidCount</c> — з чинним до кінця року строком; <c>PeopleCount</c> — потребують навчання (охоплені без чинного).</summary>
    public NeedRow(Guid calcId, Guid courseId, Guid enterpriseId, int peopleCount, int coveredCount, int validCount)
    {
        CalcId = calcId;
        CourseId = courseId;
        EnterpriseId = enterpriseId;
        PeopleCount = peopleCount;
        CoveredCount = coveredCount;
        ValidCount = validCount;
    }
}

public sealed class NeedPerson : Entity
{
    public Guid CalcId { get; private set; }
    public Guid CourseId { get; private set; }
    public Guid PersonId { get; private set; }
    public Guid EnterpriseId { get; private set; }
    public Guid DepartmentId { get; private set; }
    public DateOnly? ValidUntil { get; private set; }

    private NeedPerson() { }

    /// <summary><c>ValidUntil</c> — коли спливає строк останнього факту (null — факту немає).</summary>
    public NeedPerson(Guid calcId, Guid courseId, Guid personId, Guid enterpriseId, Guid departmentId, DateOnly? validUntil)
    {
        CalcId = calcId;
        CourseId = courseId;
        PersonId = personId;
        EnterpriseId = enterpriseId;
        DepartmentId = departmentId;
        ValidUntil = validUntil;
    }
}

/// <summary>Плановий захід (навчальна група). «Перенесено» — не стан, а <c>RescheduleCount &gt; 0</c> і історія переносів.</summary>
public sealed class TrainingEvent : Entity
{
    public Guid CourseId { get; private set; }
    public string? Title { get; private set; }
    public DateTimeOffset StartsAt { get; private set; }
    public DateTimeOffset EndsAt { get; private set; }
    public decimal DurationHours { get; private set; }
    public string? Location { get; private set; }
    public string? OnlineLinkText { get; private set; }
    public Guid ResponsiblePersonId { get; private set; }
    public Guid? ResponsibleUserId { get; private set; }
    public int Capacity { get; private set; }
    public Guid? EnterpriseId { get; private set; }
    public string Status { get; private set; } = TrainingEventStatuses.Planned;
    public int RescheduleCount { get; private set; }
    /// <summary>Вільний текст: може містити персональні дані, тож у журнал змін не потрапляє.</summary>
    [Sensitive] public string? CancelReason { get; private set; }
    public DateOnly? ActualDate { get; private set; }
    public decimal? ActualDurationHours { get; private set; }
    public Guid? FactByUserId { get; private set; }
    public DateTimeOffset? FactAt { get; private set; }

    private TrainingEvent() { }

    public const int MaxCapacity = 1000;

    public static TrainingEvent Create(Guid courseId, TrainingEventFields f) { var e = new TrainingEvent { CourseId = courseId }; e.Apply(f); return e; }

    /// <summary>Зміна полів (PR 3). Дати змінюються тут лише до перенесень PR 4; після них — через перенесення з повідомленнями.</summary>
    public void Apply(TrainingEventFields f)
    {
        Title = f.Title;
        StartsAt = f.StartsAt;
        EndsAt = f.EndsAt;
        DurationHours = f.DurationHours;
        Location = f.Location;
        OnlineLinkText = f.OnlineLinkText;
        ResponsiblePersonId = f.ResponsiblePersonId;
        ResponsibleUserId = f.ResponsibleUserId;
        Capacity = f.Capacity;
        EnterpriseId = f.EnterpriseId;
    }

    public bool Open => Status == TrainingEventStatuses.Planned;

    /// <summary>Ще може бути скасований або проведений: заплановано чи триває.</summary>
    public bool Active => Status is TrainingEventStatuses.Planned or TrainingEventStatuses.InProgress;

    /// <summary>Час початку настав: «заплановано» → «триває». False — перехід неможливий або ще рано.</summary>
    public bool Start(DateTimeOffset now)
    {
        if (!Open || StartsAt > now) return false;
        Status = TrainingEventStatuses.InProgress;
        return true;
    }

    /// <summary>Перенесення: захід лишається «заплановано», версія нагадувань зростає, попередні дати — в історію. Null — захід уже не запланований.</summary>
    public TrainingEventReschedule? Reschedule(DateTimeOffset startsAt, DateTimeOffset endsAt, decimal durationHours, string? reason, Guid by, DateTimeOffset now)
    {
        if (!Open) return null;
        var history = new TrainingEventReschedule(Id, StartsAt, EndsAt, startsAt, endsAt, reason, by, now);
        StartsAt = startsAt;
        EndsAt = endsAt;
        DurationHours = durationHours;
        RescheduleCount++;
        return history;
    }

    /// <summary>Скасування запланованого заходу або того, що триває. False — стан уже кінцевий.</summary>
    public bool Cancel(string reason)
    {
        if (!Active) return false;
        Status = TrainingEventStatuses.Cancelled;
        CancelReason = reason;
        return true;
    }

    /// <summary>Факт проведення: захід стає проведеним; повторно — виправлення (строк перевіряє <see cref="FactRules"/>). False — захід скасовано.</summary>
    public bool SetFact(DateOnly on, decimal durationHours, Guid by, DateTimeOffset now)
    {
        if (Status == TrainingEventStatuses.Cancelled) return false;
        Status = TrainingEventStatuses.Done;
        ActualDate = on;
        ActualDurationHours = durationHours;
        FactByUserId = by;
        FactAt = now;
        return true;
    }

    /// <summary>Факт внесено помилково: захід повертається в «заплановано» або «триває».</summary>
    public bool WithdrawFact(DateTimeOffset now)
    {
        if (Status != TrainingEventStatuses.Done) return false;
        Status = StartsAt > now ? TrainingEventStatuses.Planned : TrainingEventStatuses.InProgress;
        ActualDate = null;
        ActualDurationHours = null;
        FactByUserId = null;
        FactAt = null;
        return true;
    }

    /// <summary>Обліковий запис відповідального з'явився або змінився після створення заходу.</summary>
    public bool SetResponsibleUser(Guid? userId)
    {
        if (ResponsibleUserId == userId) return false;
        ResponsibleUserId = userId;
        return true;
    }
}

/// <summary>Поля заходу, які задає адміністратор навчання (без статусу й факту).</summary>
public sealed record TrainingEventFields(
    string? Title, DateTimeOffset StartsAt, DateTimeOffset EndsAt, decimal DurationHours, string? Location, string? OnlineLinkText,
    Guid ResponsiblePersonId, Guid? ResponsibleUserId, int Capacity, Guid? EnterpriseId);

public sealed class TrainingEventReschedule : Entity
{
    public Guid EventId { get; private set; }
    public DateTimeOffset OldStartsAt { get; private set; }
    public DateTimeOffset OldEndsAt { get; private set; }
    public DateTimeOffset NewStartsAt { get; private set; }
    public DateTimeOffset NewEndsAt { get; private set; }
    [Sensitive] public string? Reason { get; private set; }
    public Guid ByUserId { get; private set; }
    public DateTimeOffset At { get; private set; }

    private TrainingEventReschedule() { }

    public TrainingEventReschedule(Guid eventId, DateTimeOffset oldStart, DateTimeOffset oldEnd, DateTimeOffset newStart, DateTimeOffset newEnd, string? reason, Guid by, DateTimeOffset at)
    {
        EventId = eventId;
        OldStartsAt = oldStart;
        OldEndsAt = oldEnd;
        NewStartsAt = newStart;
        NewEndsAt = newEnd;
        Reason = reason;
        ByUserId = by;
        At = at;
    }
}

/// <summary>Учасник заходу: підрозділ і підприємство — знімок на момент запису. <c>Attended</c> null — факт не внесено.</summary>
public sealed class TrainingParticipant : Entity
{
    public Guid EventId { get; private set; }
    public Guid PersonId { get; private set; }
    public Guid DepartmentId { get; private set; }
    public Guid EnterpriseId { get; private set; }
    public Guid? UserId { get; private set; }
    public bool Planned { get; private set; }
    public bool? Attended { get; private set; }
    public Guid AddedByUserId { get; private set; }
    public DateTimeOffset AddedAt { get; private set; }

    private TrainingParticipant() { }

    /// <summary>Запланований учасник: підрозділ і підприємство — знімок основного місця роботи на момент запису.</summary>
    public TrainingParticipant(Guid eventId, Guid personId, Guid departmentId, Guid enterpriseId, Guid? userId, Guid addedBy, DateTimeOffset at)
    {
        EventId = eventId;
        PersonId = personId;
        DepartmentId = departmentId;
        EnterpriseId = enterpriseId;
        UserId = userId;
        Planned = true;
        AddedByUserId = addedBy;
        AddedAt = at;
    }

    /// <summary>Незапланований учасник: прийшов без запису, доданий разом із фактом.</summary>
    public static TrainingParticipant Unplanned(Guid eventId, Guid personId, Guid departmentId, Guid enterpriseId, Guid? userId, Guid addedBy, DateTimeOffset at) =>
        new(eventId, personId, departmentId, enterpriseId, userId, addedBy, at) { Planned = false, Attended = true };

    public void Mark(bool? attended) => Attended = attended;
}

/// <summary>Правила факту й інструктажів (БВ-16, БВ-18, Q-295) без доступу до даних.</summary>
public static class FactRules
{
    /// <summary>Скільки днів до запланованого початку може бути фактична дата: захід провели раніше.</summary>
    public const int MaxDaysBefore = 31;

    /// <summary>Останній день, коли запис із цією датою ще можна виправити: кінець наступного місяця.</summary>
    public static DateOnly EditableUntil(DateOnly on) => new DateOnly(on.Year, on.Month, 1).AddMonths(2).AddDays(-1);

    /// <summary><paramref name="recordedOn"/> — день останнього збереження: одрук у факті давнього заходу можна виправити того ж дня.</summary>
    public static bool Editable(DateOnly on, DateOnly today, DateOnly? recordedOn = null) => today <= EditableUntil(on) || recordedOn == today;
}

/// <summary>Місцевий інструктаж: поіменно; кількістю — лише люди, яких немає в системі (Q-294).</summary>
public sealed class Briefing : Entity
{
    public Guid DepartmentId { get; private set; }
    public Guid? CourseId { get; private set; }
    /// <summary>Вільний текст: може містити персональні дані, тож у журнал змін не потрапляє.</summary>
    [Sensitive] public string Topic { get; private set; } = "";
    public DateOnly HeldOn { get; private set; }
    public decimal DurationHours { get; private set; }
    public int ParticipantsCount { get; private set; }
    public Guid ByUserId { get; private set; }

    private Briefing() { }

    /// <summary><c>ParticipantsCount</c> — усі учасники: поіменні й ті, кого немає в системі.</summary>
    public static Briefing Create(Guid departmentId, Guid? courseId, string topic, DateOnly heldOn, decimal durationHours, int participantsCount, Guid by) =>
        new() { DepartmentId = departmentId, CourseId = courseId, Topic = topic, HeldOn = heldOn, DurationHours = durationHours, ParticipantsCount = participantsCount, ByUserId = by };
}

public sealed class BriefingParticipant
{
    public Guid BriefingId { get; private set; }
    public Guid PersonId { get; private set; }

    private BriefingParticipant() { }

    public BriefingParticipant(Guid briefingId, Guid personId)
    {
        BriefingId = briefingId;
        PersonId = personId;
    }
}

public sealed class EventReminder : Entity
{
    public Guid EventId { get; private set; }
    public Guid PersonId { get; private set; }
    public string Step { get; private set; } = "";
    public int Version { get; private set; }
    public string Status { get; private set; } = ReminderStatuses.Sent;
    public DateTimeOffset At { get; private set; }

    private EventReminder() { }

    public EventReminder(Guid eventId, Guid personId, string step, int version, string status, DateTimeOffset at)
    {
        EventId = eventId;
        PersonId = personId;
        Step = step;
        Version = version;
        Status = status;
        At = at;
    }
}

/// <summary>Крок нагадування: код і за скільки до початку заходу він настає.</summary>
public readonly record struct EventReminderOffset(string Step, TimeSpan Before);

/// <summary>Кроки нагадувань заходу (БВ-14) без доступу до даних.</summary>
public static class EventReminderRules
{
    public const string DefaultSteps = "7d,1d,1h";

    private static readonly Dictionary<string, EventReminderOffset> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["7d"] = new(EventReminderSteps.D7, TimeSpan.FromDays(7)),
        ["1d"] = new(EventReminderSteps.D1, TimeSpan.FromDays(1)),
        ["1h"] = new(EventReminderSteps.H1, TimeSpan.FromHours(1))
    };

    /// <summary>Налаштування <c>7d,1d,1h</c>: невідомі значення пропускаються; жодного відомого — кроки за замовчуванням. Від найдальшого до найближчого.</summary>
    public static IReadOnlyList<EventReminderOffset> Parse(string? value)
    {
        var steps = Pick(value);
        return steps.Count > 0 ? steps : Pick(DefaultSteps);
    }

    private static List<EventReminderOffset> Pick(string? value) =>
        (value ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Where(Known.ContainsKey).Select(v => Known[v])
        .Distinct().OrderByDescending(o => o.Before).ToList();

    /// <summary>
    /// Кроки, що вже настали й ще не записані: надсилається лише найближчий до початку, решта — пропущені (наздоганяння після простою чи пізнього запису).
    /// Найближчий уже оброблено — надсилати нічого. Після початку заходу кроків немає.
    /// </summary>
    public static (string? Send, IReadOnlyList<string> Skipped) Due(DateTimeOffset startsAt, DateTimeOffset now, IReadOnlyList<EventReminderOffset> steps, IReadOnlySet<string> done)
    {
        if (now >= startsAt) return (null, []);
        var reached = steps.Where(s => now >= startsAt - s.Before).OrderBy(s => s.Before).Select(s => s.Step).ToList();
        if (reached.Count == 0) return (null, []);
        var send = done.Contains(reached[0]) ? null : reached[0];
        return (send, reached.Skip(1).Where(s => !done.Contains(s)).ToList());
    }
}

/// <summary>Місячний звіт: файл — <see cref="MonthlyReportFile"/>, <c>TotalsJson</c> — лише кількості. Виправлення даних після звіту — нова версія (Q-295).</summary>
public sealed class MonthlyReport : Entity
{
    /// <summary><c>yyyy-MM</c>.</summary>
    public string Month { get; private set; } = "";
    public int Version { get; private set; }
    public DateTimeOffset GeneratedAt { get; private set; }
    public bool ByJob { get; private set; }

    /// <summary>Версію сформовано, бо дані місяця змінилися після попередньої.</summary>
    public bool Corrected { get; private set; }
    public string TotalsJson { get; private set; } = "{}";

    private MonthlyReport() { }

    public MonthlyReport(string month, int version, bool corrected, bool byJob, string totalsJson, DateTimeOffset now)
    {
        Month = month;
        Version = version;
        Corrected = corrected;
        ByJob = byJob;
        TotalsJson = totalsJson;
        GeneratedAt = now;
    }
}

/// <summary>Файл звіту (xlsx) окремою таблицею, щоб перелік звітів його не читав.</summary>
public sealed class MonthlyReportFile
{
    public Guid ReportId { get; private set; }
    public byte[] Content { get; private set; } = [];

    private MonthlyReportFile() { }

    public MonthlyReportFile(Guid reportId, byte[] content)
    {
        ReportId = reportId;
        Content = content;
    }
}

/// <summary>Дані закритого місяця змінилися: наступний прохід джоби сформує виправлену версію звіту. Лише місяць і час; рядок зникає разом із новою версією.</summary>
public sealed class MonthlyReportChange
{
    public Guid Id { get; private set; } = Guid.CreateVersion7();
    public string Month { get; private set; } = "";
    public DateTimeOffset At { get; private set; }

    private MonthlyReportChange() { }

    public MonthlyReportChange(string month, DateTimeOffset at)
    {
        Month = month;
        At = at;
    }
}

/// <summary>Підсумок для однієї особи й виду: <c>Needs</c> — потребує навчання в році; <c>ValidUntil</c> — коли спливає строк останнього факту (null — факту немає або вид одноразовий).</summary>
public readonly record struct NeedVerdict(bool Needs, DateOnly? ValidUntil);

/// <summary>Правила річної потреби (БВ-10) без доступу до даних: охоплення правилом виду й потреба за останнім фактом та періодичністю.</summary>
public static class NeedRules
{
    public static DateOnly YearEnd(int year) => new(year, 12, 31);

    /// <summary>Порожній список правила охоплення — «усі»; непорожні критерії діють разом (І).</summary>
    public static bool Covered(Course course, Guid positionId, string? category, string? function, Guid enterpriseId) =>
        (course.CoveragePositionIds.Length == 0 || course.CoveragePositionIds.Contains(positionId))
        && (course.CoverageEnterpriseIds.Length == 0 || course.CoverageEnterpriseIds.Contains(enterpriseId))
        && (course.CoverageCategories.Length == 0 || (category is not null && course.CoverageCategories.Contains(category, StringComparer.OrdinalIgnoreCase)))
        && (course.CoverageFunctions.Length == 0 || (function is not null && course.CoverageFunctions.Contains(function, StringComparer.OrdinalIgnoreCase)));

    /// <summary>
    /// Без факту — потребує. Одноразовий вид (періодичність не задана) з фактом — не потребує ніколи. Періодичний: потребує, якщо
    /// <c>дата останнього факту + періодичність</c> не пізніше 31.12 року (строк уже минув або спливе цього року).
    /// </summary>
    public static NeedVerdict Verdict(int? periodicityMonths, DateOnly? lastCompletedOn, int year)
    {
        if (lastCompletedOn is not { } last) return new NeedVerdict(true, null);
        if (periodicityMonths is not { } months) return new NeedVerdict(false, null);
        var until = last.AddMonths(months);
        return new NeedVerdict(until <= YearEnd(year), until);
    }
}
