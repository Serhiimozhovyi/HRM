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
}

/// <summary>Розрахунок річної потреби (PR 2). <c>CourseId</c> null — усі обов'язкові види.</summary>
public sealed class NeedCalc : Entity
{
    public int Year { get; private set; }
    public Guid? CourseId { get; private set; }
    public DateTimeOffset? CalculatedAt { get; private set; }
    public Guid ByUserId { get; private set; }
    public string Status { get; private set; } = NeedCalcStatuses.Running;

    private NeedCalc() { }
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
    public string? CancelReason { get; private set; }
    public DateOnly? ActualDate { get; private set; }
    public decimal? ActualDurationHours { get; private set; }
    public Guid? FactByUserId { get; private set; }
    public DateTimeOffset? FactAt { get; private set; }

    private TrainingEvent() { }
}

public sealed class TrainingEventReschedule : Entity
{
    public Guid EventId { get; private set; }
    public DateTimeOffset OldStartsAt { get; private set; }
    public DateTimeOffset OldEndsAt { get; private set; }
    public DateTimeOffset NewStartsAt { get; private set; }
    public DateTimeOffset NewEndsAt { get; private set; }
    public string? Reason { get; private set; }
    public Guid ByUserId { get; private set; }
    public DateTimeOffset At { get; private set; }

    private TrainingEventReschedule() { }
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
}

/// <summary>Місцевий інструктаж: поіменно; кількістю — лише люди, яких немає в системі (Q-294).</summary>
public sealed class Briefing : Entity
{
    public Guid DepartmentId { get; private set; }
    public Guid? CourseId { get; private set; }
    public string Topic { get; private set; } = "";
    public DateOnly HeldOn { get; private set; }
    public decimal DurationHours { get; private set; }
    public int ParticipantsCount { get; private set; }
    public Guid ByUserId { get; private set; }

    private Briefing() { }
}

public sealed class BriefingParticipant
{
    public Guid BriefingId { get; private set; }
    public Guid PersonId { get; private set; }

    private BriefingParticipant() { }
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
}

/// <summary>Місячний звіт: файл у сховищі платформи; <c>TotalsJson</c> — лише кількості. Виправлення після звіту — нова версія (Q-295).</summary>
public sealed class MonthlyReport : Entity
{
    public string Month { get; private set; } = "";
    public int Version { get; private set; }
    public DateTimeOffset GeneratedAt { get; private set; }
    public bool ByJob { get; private set; }
    public string FileKey { get; private set; } = "";
    public string TotalsJson { get; private set; } = "{}";

    private MonthlyReport() { }
}
