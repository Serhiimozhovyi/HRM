using Hrm.Platform.Domain;

namespace Hrm.Modules.Recruiting.Domain;

public static class StageCodes
{
    public const string Received = "received";
    public const string Screening = "screening";
    public const string HrInterview = "hr_interview";
    public const string ManagerInterview = "manager_interview";
    public const string SecurityCheck = "security_check";
    public const string PsychCheck = "psych_check";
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

    /// <summary>Лист, закріплений за етапом: лишається, коли лист вимкнено (<see cref="CandidateTemplate"/> = null), щоб увімкнути той самий.</summary>
    public string? LetterTemplate { get; private set; }

    private PipelineStage() { }

    public PipelineStage(string code, string name, int sortOrder, int? slaDays, bool isTerminal, string? candidateTemplate, bool notifyManager)
    {
        Code = code;
        Name = name;
        SortOrder = sortOrder;
        SlaDays = slaDays;
        IsTerminal = isTerminal;
        CandidateTemplate = candidateTemplate;
        LetterTemplate = candidateTemplate;
        NotifyManager = notifyManager;
        IsActive = true;
    }

    /// <summary>Новий власний етап: код генерується, бо логіка системи на нього не спирається.</summary>
    public static PipelineStage Custom(string name, int sortOrder, int? slaDays, bool letter, bool notifyManager)
    {
        var stage = new PipelineStage($"custom_{Guid.NewGuid():N}"[..15], name, sortOrder, slaDays, false, null, notifyManager);
        stage.SetLetter(letter);
        return stage;
    }

    public void Configure(string name, int? slaDays, bool letter, bool notifyManager)
    {
        if (IsTerminal && slaDays is not null)
            throw new AppException("stage_sla_not_applicable", "Завершальний етап не має строку.");
        if (letter && Code == StageCodes.Hired)
            throw new AppException("stage_letter_not_applicable", "Для найму автоматичного листа немає: кандидату пишуть під час адаптації.");
        Name = name;
        SlaDays = slaDays;
        NotifyManager = notifyManager;
        SetLetter(letter);
    }

    public void PlaceAt(int sortOrder) => SortOrder = sortOrder;

    public void SwitchOn() => IsActive = true;

    public void SwitchOff(int activeApplications)
    {
        if (!StageRules.CanSwitchOff(Code))
            throw new AppException("stage_required", $"Етап «{Name}» потрібен для роботи системи, вимкнути його не можна.", 409);
        if (activeApplications > 0)
            throw new AppException("stage_in_use", $"На етапі «{Name}» зараз є кандидати: {activeApplications}. Спершу переведіть їх на інші етапи.", 409);
        IsActive = false;
    }

    private void SetLetter(bool on) => CandidateTemplate = on ? LetterTemplate ??= StageRules.DefaultLetter : null;
}

/// <summary>
/// Межі налаштування воронки (БВ-10): на ці етапи спираються анкета кандидата, перевірки, офер, аналітика й кабінет керівника, тож їхній
/// взаємний порядок сталий. Власні етапи можна ставити будь-де між першим етапом і офером.
/// </summary>
public static class StageRules
{
    /// <summary>Загальний лист «кандидат на наступному етапі» для етапів без власного тексту (шаблон Notifications).</summary>
    public const string DefaultLetter = "candidate.next-stage";
    public const int MaxStages = 30;

    private static readonly string[] MainOrder =
        [StageCodes.Received, StageCodes.Screening, StageCodes.HrInterview, StageCodes.ManagerInterview, StageCodes.Offer];
    private static readonly string[] Checks = [StageCodes.SecurityCheck, StageCodes.PsychCheck];

    public static bool IsSystem(string code) => MainOrder.Contains(code) || Checks.Contains(code) || code is StageCodes.Hired or StageCodes.Rejected;

    /// <summary>Вимкнути можна власні етапи, скринінг і співбесіду з HR: решту читає логіка інших функцій.</summary>
    public static bool CanSwitchOff(string code) => !IsSystem(code) || code is StageCodes.Screening or StageCodes.HrInterview;

    /// <summary>Помилка порядку робочих етапів (разом із вимкненими) або null.</summary>
    public static string? OrderError(IReadOnlyList<string> codes)
    {
        if (codes.Count == 0 || codes[0] != StageCodes.Received) return "Першим завжди стоїть етап отримання резюме.";
        if (codes[^1] != StageCodes.Offer) return "Офер завжди останній перед наймом.";
        var main = codes.Where(MainOrder.Contains).ToList();
        if (!main.SequenceEqual(MainOrder)) return "Скринінг, співбесіда з HR і співбесіда з керівником ідуть саме в такому порядку.";
        var manager = codes.ToList().IndexOf(StageCodes.ManagerInterview);
        return codes.Select((c, i) => (c, i)).Any(x => Checks.Contains(x.c) && x.i < manager)
            ? "Перевірки служби безпеки й психолога йдуть після співбесіди з керівником." : null;
    }

    /// <summary>
    /// Індекс етапу серед увімкнених для аналітики. Вимкнений етап зараховується як попередній увімкнений: кандидати, що колись на ньому були,
    /// не випадають із воронки.
    /// </summary>
    public static Dictionary<string, int> FunnelIndex(IEnumerable<PipelineStage> stages)
    {
        var index = new Dictionary<string, int>();
        var i = -1;
        foreach (var s in stages.OrderBy(s => s.SortOrder)) index[s.Code] = s.IsActive ? ++i : i;
        return index;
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
