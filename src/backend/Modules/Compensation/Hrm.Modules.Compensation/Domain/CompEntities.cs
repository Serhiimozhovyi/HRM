using Hrm.Platform.Domain;

namespace Hrm.Modules.Compensation.Domain;

/// <summary>
/// Зарплатний діапазон посади (або грейду) за підприємством чи загальний, з датою початку дії. Суми — <c>[Sensitive]</c> (у журнал змін — лише назви полів).
/// Імпорт повністю замінює діапазони джерела: старі отримують <see cref="ReplacedAt"/> і живуть до ретенції (TDD «Ретенція»), чинні — без неї.
/// </summary>
public sealed class SalaryRange : Entity
{
    /// <summary>Джерело Org, у якому зіставлено посаду й підприємство (<c>file:org</c>, база 1С).</summary>
    public string Source { get; private set; } = "";
    public Guid? PositionId { get; private set; }

    /// <summary>Грейд замість посади (Q-158): зберігається, але в Org грейду немає, тож у перевірці «нижче діапазону» поки не бере участі (Q-173).</summary>
    public string? Grade { get; private set; }

    /// <summary>Підприємство; null — загальний діапазон (діє, якщо для підприємства свого немає).</summary>
    public Guid? EnterpriseId { get; private set; }

    public DateOnly ValidFrom { get; private set; }
    [Sensitive] public decimal Min { get; private set; }
    [Sensitive] public decimal? Mid { get; private set; }
    [Sensitive] public decimal Max { get; private set; }
    public Guid ImportId { get; private set; }
    public DateTimeOffset? ReplacedAt { get; private set; }
    public Guid? ReplacedByImportId { get; private set; }

    private SalaryRange() { }

    public SalaryRange(string source, Guid? positionId, string? grade, Guid? enterpriseId, DateOnly validFrom, decimal min, decimal? mid, decimal max, Guid importId)
    {
        Source = source;
        PositionId = positionId;
        Grade = grade;
        EnterpriseId = enterpriseId;
        ValidFrom = validFrom;
        Min = min;
        Mid = mid;
        Max = max;
        ImportId = importId;
    }

    public void Replace(Guid importId, DateTimeOffset at)
    {
        ReplacedAt = at;
        ReplacedByImportId = importId;
    }
}

/// <summary>Журнал імпорту діапазонів: лічильники, попередження й помилки (номер рядка, ext_ref і код — без сум).</summary>
public sealed class ImportRun : Entity
{
    public string Adapter { get; private set; } = "";
    public string Source { get; private set; } = "";
    public DateTimeOffset StartedAt { get; private set; }
    public DateTimeOffset? FinishedAt { get; private set; }
    public Guid? ByUserId { get; private set; }
    public bool DryRun { get; private set; }

    /// <summary>
    /// Підприємства, діапазони яких замінював імпортер з областю «підприємство»; null — імпорт з областю «все» (усе джерело). Журнал імпортів показує рядок
    /// користувачу з областю «підприємство», лише якщо всі ці підприємства в його області.
    /// </summary>
    public Guid[]? EnterpriseIds { get; private set; }

    public int Inserted { get; private set; }
    public int Replaced { get; private set; }
    public int Rejected { get; private set; }

    /// <summary>Вилки змінено. Відхилений файл (з 2026-12-22 — будь-яка помилка рядка) лічильників заміни не має; раніше застосовані з пропуском рядків їх мають.</summary>
    public bool Applied => !DryRun && (Rejected == 0 || Inserted > 0 || Replaced > 0);

    /// <summary>jsonb: масив <c>{row, extRef, code}</c>.</summary>
    public string Warnings { get; private set; } = "[]";

    /// <summary>jsonb: масив <c>{row, extRef, code}</c>.</summary>
    public string Errors { get; private set; } = "[]";

    private ImportRun() { }

    public ImportRun(Guid id, string adapter, string source, DateTimeOffset startedAt, Guid? byUserId, bool dryRun, Guid[]? enterpriseIds = null)
    {
        EnterpriseIds = enterpriseIds;
        Id = id;
        Adapter = adapter;
        Source = source;
        StartedAt = startedAt;
        ByUserId = byUserId;
        DryRun = dryRun;
    }

    public void Finish(int inserted, int replaced, int rejected, string warnings, string errors, DateTimeOffset at)
    {
        Inserted = inserted;
        Replaced = replaced;
        Rejected = rejected;
        Warnings = warnings;
        Errors = errors;
        FinishedAt = at;
    }
}

/// <summary>
/// Знімок окладу трудових відносин за місяць (ADR-0021). Заморожені після закриття місяця: особа, підрозділ, підприємство, посада, FTE, оклад за повну
/// ставку. Перераховуються щоночі для всіх місяців: мінімум діапазону й ознака «нижче діапазону». Пишеться пакетом (<c>CompBulkWriter</c>), у журнал змін
/// не потрапляє (<c>ShouldAudit = false</c>).
/// </summary>
public sealed class SalaryMonth
{
    public DateOnly Month { get; init; }
    public Guid EmploymentId { get; init; }
    public Guid PersonId { get; init; }
    public Guid DepartmentId { get; init; }
    public Guid EnterpriseId { get; init; }
    public Guid PositionId { get; init; }
    public decimal Fte { get; init; }
    [Sensitive] public decimal? SalaryFullRate { get; init; }
    [Sensitive] public decimal? RangeMin { get; init; }
    public bool BelowRange { get; init; }

    /// <summary>На кінець місяця триває довга відсутність чи декрет (<c>reports.long-absence-days</c>), без виду: контроль ФОП показує лише кількість від порогу групи.</summary>
    public bool LongAbsent { get; init; }

    /// <summary>Місяць закрито (заморожено): нічна джоба більше не перебудовує рядки, лише перераховує відповідність діапазону.</summary>
    public bool Closed { get; init; }

    public DateTimeOffset BuiltAt { get; init; }
}

public static class CompAdapters
{
    public const string File = "file";
    public const string Stub = "stub";
    public const string OneC = "onec";

    public static readonly IReadOnlyList<string> StubEnvironments = ["Local", "CI", "Testing"];

    public static bool StubAllowed(string environment, bool allowStubFlag) =>
        allowStubFlag && StubEnvironments.Contains(environment, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Перевірка конфігурації <c>Compensation:Adapter</c>: порожньо чи <c>file</c> — лише завантаження файлу C&amp;B; <c>stub</c> — лише в Local, CI, Testing і з
    /// <c>Compensation:AllowStub=true</c> (вигадані діапазони не повинні потрапити в робоче середовище); <c>onec</c> ще не реалізовано; інше — помилка.
    /// </summary>
    public static void Validate(string? adapter, string environment, bool allowStubFlag)
    {
        switch ((adapter ?? "").Trim().ToLowerInvariant())
        {
            case "" or File:
                return;
            case Stub:
                if (!StubAllowed(environment, allowStubFlag))
                    throw new InvalidOperationException(
                        $"Compensation:Adapter=stub дозволений лише в середовищах {string.Join(", ", StubEnvironments)} і з Compensation:AllowStub=true, а не в «{environment}»: вигадані діапазони не повинні потрапити в робоче середовище.");
                return;
            case OneC:
                throw new InvalidOperationException("Compensation:Adapter=onec: адаптер 1С ще не реалізовано (Q-11, Q-158); діапазони завантажує C&B файлом (file).");
            default:
                throw new InvalidOperationException($"Compensation:Adapter: невідомий адаптер «{adapter}» (file або stub).");
        }
    }
}
