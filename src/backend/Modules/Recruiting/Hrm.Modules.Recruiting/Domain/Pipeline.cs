using Hrm.Platform.Domain;

namespace Hrm.Modules.Recruiting.Domain;

public static class StageCodes
{
    public const string Received = "received";
    public const string Offer = "offer";
    public const string Hired = "hired";
    public const string Rejected = "rejected";

    /// <summary>Службовий код в історії переходів: заявку знято, бо вакансію закрито. Не є етапом воронки.</summary>
    public const string Withdrawn = "withdrawn";
}

/// <summary>Довідник етапів воронки (БВ-10); сідиться міграцією, налаштовується.</summary>
public sealed class PipelineStage : Entity
{
    public string Code { get; private set; } = "";
    public string Name { get; private set; } = "";
    public int SortOrder { get; private set; }

    /// <summary>Строк етапу в календарних днях; null — без SLA (термінальні етапи).</summary>
    public int? SlaDays { get; private set; }
    public bool IsTerminal { get; private set; }

    /// <summary>Код шаблону листа кандидату (Notifications); null — лист не йде.</summary>
    public string? CandidateTemplate { get; private set; }
    public bool NotifyManager { get; private set; }
    public bool IsActive { get; private set; }

    private PipelineStage() { }

    public PipelineStage(string code, string name, int sortOrder, int? slaDays, bool isTerminal, string? candidateTemplate, bool notifyManager)
    {
        Code = code;
        Name = name;
        SortOrder = sortOrder;
        SlaDays = slaDays;
        IsTerminal = isTerminal;
        CandidateTemplate = candidateTemplate;
        NotifyManager = notifyManager;
        IsActive = true;
    }
}

/// <summary>Довідник джерел кандидатів (БВ-7).</summary>
public sealed class CandidateSource : Entity
{
    public string Code { get; private set; } = "";
    public string Name { get; private set; } = "";
    public int SortOrder { get; private set; }
    public bool IsActive { get; private set; }

    private CandidateSource() { }
}

public static class SlaCalculator
{
    /// <summary>Кінець строку етапу: вхід на етап + SLA в календарних днях; без SLA — null.</summary>
    public static DateTimeOffset? DueAt(DateTimeOffset enteredAt, int? slaDays) =>
        slaDays is > 0 ? enteredAt.AddDays(slaDays.Value) : null;

    public static bool IsOverdue(DateTimeOffset? dueAt, DateTimeOffset now) => dueAt is { } due && due < now;

    private static readonly TimeZoneInfo Kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    private static int KyivDay(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, Kyiv).DateTime).DayNumber;

    /// <summary>Скільки календарних діб за Києвом минуло від входу на етап (0 — увійшов сьогодні).</summary>
    public static int DaysOnStage(DateTimeOffset enteredAt, DateTimeOffset now) => Math.Max(0, KyivDay(now) - KyivDay(enteredAt));

    /// <summary>
    /// На скільки календарних діб за Києвом прострочено строк: різниця дат «зараз» і строку; <c>0</c> — прострочено сьогодні
    /// (строк минув, але дата та сама). <c>null</c>, якщо не прострочено або строку немає.
    /// </summary>
    public static int? OverdueDays(DateTimeOffset? dueAt, DateTimeOffset now) =>
        dueAt is { } due && due < now ? Math.Max(0, KyivDay(now) - KyivDay(due)) : null;
}
