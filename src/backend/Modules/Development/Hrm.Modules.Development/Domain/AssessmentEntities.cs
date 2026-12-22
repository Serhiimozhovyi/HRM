using Hrm.Platform.Domain;

namespace Hrm.Modules.Development.Domain;

// ---- Зріз 4: оціночні сесії й оцінка 360 (БВ-8, ADR-0029). Лише id, коди, дати й зашифровані тексти: імен і посад у develop немає. ----

public static class CompetencyModelStatuses
{
    public const string Draft = "draft";
    public const string Active = "active";
    public const string Archived = "archived";
}

public static class AssessmentSessionStatuses
{
    public const string Draft = "draft";
    public const string Active = "active";
    public const string Closed = "closed";
    public const string Cancelled = "cancelled";

    public static readonly IReadOnlyList<string> All = [Draft, Active, Closed, Cancelled];
}

/// <summary>Хто оцінює. Самооцінка й керівник — іменні (по одному), колеги й підлеглі — анонімні групи.</summary>
public static class AssessmentRoles
{
    public const string Self = "self";
    public const string Manager = "manager";
    public const string Peer = "peer";
    public const string Report = "report";

    public static readonly IReadOnlyList<string> All = [Self, Manager, Peer, Report];

    public static bool IsAnonymous(string role) => role is Peer or Report;
}

/// <summary>Групи результату: ролі, а також <see cref="Colleagues"/> — колеги й підлеглі разом, коли одна з груп менша за поріг.</summary>
public static class AssessmentGroups
{
    public const string Colleagues = "colleagues";
}

public static class AssessmentRaterStatuses
{
    public const string Invited = "invited";
    public const string Submitted = "submitted";
    public const string Declined = "declined";
}

/// <summary>Обмеження моделі, сесії й анкети. Чисті функції.</summary>
public static class AssessmentLimits
{
    public const int MaxTitle = 200;
    public const int MaxDescription = 2000;
    public const int MaxCompetencies = 30;
    public const int MaxIndicators = 10;
    public const int MaxIndicator = 500;
    public const int MinScale = 2;
    public const int MaxScale = 10;
    public const int MaxScaleLabel = 100;
    public const int MaxRaters = 30;
    public const int MaxSubjects = 300;
    public const int MaxAnswerText = 2000;
    public const int MaxConclusion = 4000;
    public const int MaxPeriodDays = 180;

    /// <summary>Менший поріг анонімності налаштувати не можна (ADR-0029).</summary>
    public const int MinGroupFloor = 3;
    public const int MaxGroup = 10;
}

/// <summary>
/// Модель компетенцій: шкала (назви рівнів від 1) і перелік компетенцій з поведінковими індикаторами. Змінюється лише чернетка; чинну копіюють у нову чернетку,
/// тож результати минулих сесій не змінюються. <see cref="IsSample"/> — тестова модель з сіду, не затверджена HR.
/// </summary>
public sealed class CompetencyModel : Entity
{
    public string Title { get; private set; } = "";
    public string? Description { get; private set; }
    public string[] Scale { get; private set; } = [];
    public string Status { get; private set; } = CompetencyModelStatuses.Draft;
    public bool IsSample { get; private set; }

    private CompetencyModel() { }

    public CompetencyModel(string title, string? description, IEnumerable<string> scale, bool isSample = false)
    {
        Title = title.Trim();
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        Scale = scale.Select(s => s.Trim()).ToArray();
        IsSample = isSample;
    }

    public bool IsDraft => Status == CompetencyModelStatuses.Draft;

    public void Update(string title, string? description, IEnumerable<string> scale)
    {
        if (!IsDraft) throw new AppException("model_locked", "Чинну модель змінити не можна: створіть копію й змініть її.", 409);
        Title = title.Trim();
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        Scale = scale.Select(s => s.Trim()).ToArray();
    }

    public void Activate()
    {
        if (!IsDraft) throw new AppException("model_status_invalid", "Затвердити можна лише чернетку.", 409);
        Status = CompetencyModelStatuses.Active;
    }

    public void Archive()
    {
        if (Status == CompetencyModelStatuses.Archived) throw new AppException("model_status_invalid", "Модель уже в архіві.", 409);
        Status = CompetencyModelStatuses.Archived;
    }
}

public sealed class Competency : Entity
{
    public Guid ModelId { get; private set; }
    public int Position { get; private set; }
    public string? Category { get; private set; }
    public string Title { get; private set; } = "";
    public string? Description { get; private set; }
    public string[] Indicators { get; private set; } = [];

    private Competency() { }

    public Competency(Guid modelId, int position, string? category, string title, string? description, IEnumerable<string> indicators)
    {
        ModelId = modelId;
        Position = position;
        Category = string.IsNullOrWhiteSpace(category) ? null : category.Trim();
        Title = title.Trim();
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        Indicators = indicators.Select(i => i.Trim()).Where(i => i.Length > 0).ToArray();
    }
}

/// <summary>Оціночна сесія: модель, вікно відповідей, які ролі оцінюють. Результати рахуються один раз — при закритті.</summary>
public sealed class AssessmentSession : Entity
{
    public string Title { get; private set; } = "";
    public Guid ModelId { get; private set; }
    public string[] Roles { get; private set; } = [];
    public DateOnly EndsOn { get; private set; }
    public string Status { get; private set; } = AssessmentSessionStatuses.Draft;
    public Guid OwnerUserId { get; private set; }

    /// <summary>Поріг анонімності, зафіксований при запуску: зміна налаштування посеред збору не розкриває вже надані відповіді.</summary>
    public int MinGroup { get; private set; }

    public DateTimeOffset? ActivatedAt { get; private set; }
    public DateTimeOffset? ClosedAt { get; private set; }

    /// <summary>Дата завершення, про яку вже нагадано (раз на дату).</summary>
    public DateOnly? RemindedFor { get; private set; }

    private AssessmentSession() { }

    public AssessmentSession(string title, Guid modelId, IEnumerable<string> roles, DateOnly endsOn, Guid owner)
    {
        Title = title.Trim();
        ModelId = modelId;
        Roles = Order(roles);
        EndsOn = endsOn;
        OwnerUserId = owner;
    }

    public bool IsDraft => Status == AssessmentSessionStatuses.Draft;
    public bool IsActive => Status == AssessmentSessionStatuses.Active;
    public bool IsClosed => Status == AssessmentSessionStatuses.Closed;
    public bool IsOpen => IsDraft || IsActive;

    private static string[] Order(IEnumerable<string> roles)
    {
        var set = roles.ToHashSet();
        return AssessmentRoles.All.Where(set.Contains).ToArray();
    }

    public static AppException StatusInvalid(string message) => new("assessment_status_invalid", message, 409);

    public void EnsureOpen()
    {
        if (!IsOpen) throw StatusInvalid("Сесію завершено або скасовано: змінювати її не можна.");
    }

    /// <summary>Після запуску змінюються лише назва й дата завершення: інші модель чи ролі зробили б надані відповіді непорівнюваними.</summary>
    public void Update(string title, Guid modelId, IEnumerable<string> roles, DateOnly endsOn)
    {
        EnsureOpen();
        var ordered = Order(roles);
        if (IsActive && (modelId != ModelId || !ordered.SequenceEqual(Roles)))
            throw new AppException("assessment_locked", "Після запуску модель і ролі не змінюються.", 409);
        Title = title.Trim();
        ModelId = modelId;
        Roles = ordered;
        EndsOn = endsOn;
    }

    public void Activate(DateTimeOffset now, int minGroup)
    {
        if (!IsDraft) throw StatusInvalid("Запустити можна лише чернетку.");
        Status = AssessmentSessionStatuses.Active;
        ActivatedAt = now;
        MinGroup = minGroup;
    }

    public void Close(DateTimeOffset now)
    {
        if (!IsActive) throw StatusInvalid("Завершити можна лише запущену сесію.");
        Status = AssessmentSessionStatuses.Closed;
        ClosedAt = now;
    }

    public void Cancel(DateTimeOffset now)
    {
        EnsureOpen();
        Status = AssessmentSessionStatuses.Cancelled;
        ClosedAt = now;
    }

    public void Reminded() => RemindedFor = EndsOn;
}

/// <summary>
/// Кого оцінюють у сесії. <see cref="DepartmentId"/> — знімок підрозділу (область). <see cref="Overall"/> — загальна оцінка видимих груп на момент закриття.
/// Висновок пише HR; працівник бачить результат лише після <see cref="Release"/>.
/// </summary>
public sealed class AssessmentSubject : Entity
{
    public Guid SessionId { get; private set; }
    public Guid PersonId { get; private set; }
    public Guid DepartmentId { get; private set; }
    [Sensitive] public decimal? Overall { get; private set; }
    [Sensitive] public string Conclusion { get; private set; } = "";
    public Guid? ConclusionByUserId { get; private set; }
    public DateTimeOffset? ReleasedAt { get; private set; }
    public Guid? ReleasedByUserId { get; private set; }

    private AssessmentSubject() { }

    public AssessmentSubject(Guid sessionId, Guid personId, Guid departmentId)
    {
        SessionId = sessionId;
        PersonId = personId;
        DepartmentId = departmentId;
    }

    public void SetDepartment(Guid departmentId) => DepartmentId = departmentId;

    public void SetOverall(decimal? overall) => Overall = overall;

    public void SetConclusion(string cipher, Guid userId)
    {
        if (ReleasedAt is not null) throw new AppException("assessment_released", "Результат уже відкрито працівнику: висновок не змінюється.", 409);
        Conclusion = cipher;
        ConclusionByUserId = userId;
    }

    public void Release(DateTimeOffset now, Guid userId)
    {
        if (ReleasedAt is not null) throw new AppException("assessment_released", "Результат уже відкрито працівнику.", 409);
        if (Conclusion.Length == 0) throw new AppException("conclusion_required", "Спершу напишіть висновок: працівник бачить його разом з оцінками.");
        ReleasedAt = now;
        ReleasedByUserId = userId;
        Raise(new Contracts.AssessmentReleased(Id));
    }
}

/// <summary>Хто оцінює особу й чи відповів. Самої відповіді тут немає й зв'язку з нею теж (ADR-0029).</summary>
public sealed class AssessmentRater : Entity
{
    public Guid SubjectId { get; private set; }
    public Guid PersonId { get; private set; }
    public string Role { get; private set; } = "";
    public string Status { get; private set; } = AssessmentRaterStatuses.Invited;

    private AssessmentRater() { }

    public AssessmentRater(Guid subjectId, Guid personId, string role)
    {
        SubjectId = subjectId;
        PersonId = personId;
        Role = role;
    }

    public bool IsInvited => Status == AssessmentRaterStatuses.Invited;

    private void EnsureInvited()
    {
        if (!IsInvited) throw new AppException("assessment_answered", "Ви вже відповіли на цю анкету.", 409);
    }

    public void Submit()
    {
        EnsureInvited();
        Status = AssessmentRaterStatuses.Submitted;
    }

    public void Decline()
    {
        EnsureInvited();
        if (Role == AssessmentRoles.Self) throw new AppException("assessment_self_decline", "Від самооцінки відмовитись не можна.");
        Status = AssessmentRaterStatuses.Declined;
    }

    /// <summary>Відповідь не збереглася через збій: анкету можна заповнити ще раз.</summary>
    public void Reopen() => Status = AssessmentRaterStatuses.Invited;
}

/// <summary>
/// Відповідь під час збору: окрема транзакція від статусу оцінювача, id — v4, без людини, часу й аудиту. Оцінки й коментарі — одним шифротекстом
/// (<see cref="Payload"/>), прив'язаним до рядка.
/// </summary>
public sealed class AssessmentAnswerQueueRow
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SubjectId { get; set; }
    public string Role { get; set; } = "";
    [Sensitive] public string Payload { get; set; } = "";
}

/// <summary>Відповідь після закриття: рядки всієї сесії вставлено разом і перемішано, з новими v4 id (ADR-0029).</summary>
public sealed class AssessmentAnswerRow
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SubjectId { get; set; }
    public string Role { get; set; } = "";
    [Sensitive] public string Payload { get; set; } = "";
}

// ---- Підрахунок результату. Чисті функції. ----

/// <summary>Розшифрована відповідь: оцінка за компетенцією (null — «не можу оцінити») і два відкриті питання.</summary>
public sealed record AssessmentAnswer(string Role, IReadOnlyDictionary<Guid, int?> Scores, string? Strengths, string? Growth);

/// <summary>Середні однієї групи; компетенція без значення — оцінок замало для показу.</summary>
public sealed record AssessmentGroupResult(string Group, IReadOnlyDictionary<Guid, decimal?> Scores, decimal? Average);

/// <summary>Результат. <see cref="Withheld"/> — є відповіді колег чи підлеглих, яких замало для показу.</summary>
public sealed record AssessmentResult(
    IReadOnlyList<AssessmentGroupResult> Groups, IReadOnlyDictionary<Guid, decimal?> Overall, decimal? Average, bool Withheld);

public static class AssessmentScoring
{
    /// <summary>
    /// Анонімні групи показуються, лише якщо в групі не менше <paramref name="minGroup"/> відповідей. Якщо одна з двох груп менша, показується тільки їхня сума
    /// («колеги й підлеглі разом»): сума поряд з окремою групою дала б меншу групу відніманням. Загальна оцінка — середнє видимих груп без самооцінки.
    /// </summary>
    public static AssessmentResult Compute(IReadOnlyCollection<AssessmentAnswer> answers, IReadOnlyList<Guid> competencies, int minGroup)
    {
        var groups = new List<AssessmentGroupResult>();
        foreach (var role in new[] { AssessmentRoles.Self, AssessmentRoles.Manager })
        {
            var own = answers.Where(a => a.Role == role).ToList();
            if (own.Count > 0) groups.Add(Group(role, own, competencies, 1));
        }
        var peers = answers.Where(a => a.Role == AssessmentRoles.Peer).ToList();
        var reports = answers.Where(a => a.Role == AssessmentRoles.Report).ToList();
        var withheld = false;
        if ((peers.Count == 0 || peers.Count >= minGroup) && (reports.Count == 0 || reports.Count >= minGroup))
        {
            if (peers.Count > 0) groups.Add(Group(AssessmentRoles.Peer, peers, competencies, minGroup));
            if (reports.Count > 0) groups.Add(Group(AssessmentRoles.Report, reports, competencies, minGroup));
        }
        else if (peers.Count > 0 && reports.Count > 0 && peers.Count + reports.Count >= minGroup)
            groups.Add(Group(AssessmentGroups.Colleagues, [.. peers, .. reports], competencies, minGroup));
        else withheld = true;

        var others = groups.Where(g => g.Group != AssessmentRoles.Self).ToList();
        var overall = competencies.ToDictionary(c => c, c => Mean(others.Select(g => g.Scores[c])));
        return new AssessmentResult(groups, overall, Mean(overall.Values), withheld);
    }

    /// <summary>Коментарі анонімних груп — разом, без ролі, лише від <paramref name="minGroup"/> коментарів на питання.</summary>
    public static IReadOnlyList<string> AnonymousComments(IEnumerable<AssessmentAnswer> answers, Func<AssessmentAnswer, string?> pick, int minGroup)
    {
        var texts = answers.Where(a => AssessmentRoles.IsAnonymous(a.Role)).Select(pick).Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t!).ToList();
        return texts.Count >= minGroup ? texts : [];
    }

    private static AssessmentGroupResult Group(string group, IReadOnlyCollection<AssessmentAnswer> answers, IReadOnlyList<Guid> competencies, int min)
    {
        var scores = competencies.ToDictionary(c => c, c =>
        {
            var given = answers.Select(a => a.Scores.GetValueOrDefault(c)).Where(s => s is not null).Select(s => (decimal)s!.Value).ToList();
            return given.Count >= min ? Round(given.Average()) : (decimal?)null;
        });
        return new AssessmentGroupResult(group, scores, Mean(scores.Values));
    }

    private static decimal? Mean(IEnumerable<decimal?> values)
    {
        var known = values.Where(v => v is not null).Select(v => v!.Value).ToList();
        return known.Count == 0 ? null : Round(known.Average());
    }

    private static decimal Round(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);
}

/// <summary>Тестова модель компетенцій для Local і демо-стенду. Не затверджена HR (Q-181): замінюється своєю на екрані «Моделі компетенцій» без змін коду.</summary>
public static class SampleCompetencyModel
{
    public const string Title = "Тестова модель компетенцій (не затверджена HR)";
    public const string Description = "Приклад для перевірки оціночних сесій. Перед роботою з людьми замініть на модель, погоджену HR.";

    public static readonly IReadOnlyList<string> Scale = ["Не проявляє", "Проявляє інколи", "Проявляє стабільно", "Проявляє й допомагає іншим", "Є прикладом для компанії"];

    public static readonly IReadOnlyList<(string Category, string Title, string Description, string[] Indicators)> Items =
    [
        ("Корпоративні", "Орієнтація на результат", "Доводить справи до кінця в погоджений строк.", ["Ставить зрозумілі цілі й пріоритети", "Попереджає про ризик зриву строку заздалегідь"]),
        ("Корпоративні", "Командна робота", "Ділиться інформацією й допомагає колегам.", ["Виконує домовленості з суміжними підрозділами", "Обговорює розбіжності відкрито й з повагою"]),
        ("Корпоративні", "Відповідальність і безпека", "Дотримується правил і визнає помилки.", ["Дотримується вимог охорони праці", "Повідомляє про проблему, а не приховує її"]),
        ("Професійні", "Професійні знання", "Володіє знаннями, потрібними на посаді, і застосовує їх.", ["Обґрунтовує рішення фактами", "Вчиться новому й ділиться знаннями"]),
        ("Управлінські", "Розвиток людей", "Допомагає іншим зростати. Якщо людина нікого не навчає, оберіть «Не можу оцінити».", ["Дає конкретний зворотний зв'язок", "Доручає завдання, на яких люди вчаться"]),
        ("Управлінські", "Прийняття рішень", "Вчасно ухвалює зважені рішення.", ["Збирає потрібні дані перед рішенням", "Пояснює причини рішення"])
    ];
}
