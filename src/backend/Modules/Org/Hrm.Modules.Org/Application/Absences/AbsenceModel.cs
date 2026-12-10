using Hrm.Modules.Org.Contracts;

namespace Hrm.Modules.Org.Application.Absences;

/// <summary>Налаштування відсутностей (Settings, ADR-0006): значення за замовчуванням у коді дублюються міграцією Settings.</summary>
public static class OrgAbsenceSettings
{
    public const string KindMap = "org.absence-kind-map";
    public const string WindowBackDays = "org.absence-window-back-days";
    public const int DefaultWindowBackDays = 31;
    public const string WindowForwardDays = "org.absence-window-forward-days";
    public const int DefaultWindowForwardDays = 366;
    public const string RetentionMonths = "org.absence-retention-months";
    public const int DefaultRetentionMonths = 24;

    /// <summary>Скільки днів у минуле може починатися вікно заміни (захист від видалення всієї історії одним файлом).</summary>
    public const string WindowMaxBackDays = "org.absence-window-max-back-days";
    public const int DefaultWindowMaxBackDays = 400;

    /// <summary>Масове видалення: більше за цю кількість рядків (відсутностей чи залишків) за один пакет потребує підтвердження.</summary>
    public const string DeleteMaxRows = "org.absence-delete-max-rows";
    public const int DefaultDeleteMaxRows = 200;

    /// <summary>Масове видалення: більше за цю частку (%) наявних рядків у межах пакета потребує підтвердження (від <see cref="DeletePercentMinRows"/> рядків).</summary>
    public const string DeleteMaxPercent = "org.absence-delete-max-percent";
    public const int DefaultDeleteMaxPercent = 20;

    /// <summary>Відсотковий поріг не діє, поки видаляється не більше стількох рядків: скасувати 1–2 відпустки з кількох — звичайна справа.</summary>
    public const int DeletePercentMinRows = 10;

    /// <summary>Масове видалення: понад <paramref name="maxRows"/> рядків або (від <see cref="DeletePercentMinRows"/> рядків) понад <paramref name="maxPercent"/> % наявних.</summary>
    public static bool ExceedsMassDelete(int deleted, int existing, int maxRows, int maxPercent) =>
        deleted > maxRows || (deleted > DeletePercentMinRows && existing > 0 && (long)deleted * 100 > (long)existing * maxPercent);

    /// <summary>Найменший допустимий залишок щорічної відпустки, днів: від'ємний — відпустка авансом (Q-64).</summary>
    public const decimal MinAnnualDaysLeft = -60m;
    public const decimal MaxAnnualDaysLeft = 9999.99m;

    /// <summary>
    /// Мапа «код або назва виду з 1С → вид із п'яти». Коди <c>annual_leave</c> … <c>other</c> приймаються завжди й без мапи. Військова
    /// служба, навчальна відпустка й інше — <c>other</c>: військовий облік у копію відсутностей не потрапляє, причини немає.
    /// </summary>
    public const string DefaultKindMap = """
        {"Щорічна відпустка":"annual_leave","Відпустка без збереження заробітної плати":"unpaid_leave","Лікарняний":"sick_leave",
        "Відпустка по вагітності та пологах":"maternity_leave","Відпустка по догляду за дитиною":"maternity_leave",
        "Військова служба":"other","Навчальна відпустка":"other","Інша відпустка":"other"}
        """;
}

/// <summary>Календарні дні за Києвом.</summary>
internal static class Kyiv
{
    public static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    public static DateOnly Today(TimeProvider time) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), Zone).DateTime);
}

public sealed record AbsenceRecord(string ExtRef, string EmploymentExtRef, string KindCode, DateOnly Start, DateOnly End, bool Planned)
{
    /// <summary>Номер рядка файлу (0 для адаптерів без рядків) для помилок у звіті.</summary>
    public int Row { get; init; }
}

public sealed record BalanceRecord(string EmploymentExtRef, decimal AnnualDaysLeft)
{
    public int Row { get; init; }
}

/// <summary>
/// Пакет відсутностей від адаптера (TDD «Порт IAbsenceSource»): вікно заміни [From, To] і записи; <see cref="Balances"/> = null — залишки не
/// змінюються, інакше замінюють усі залишки джерела на дату <see cref="BalancesAsOf"/>.
/// </summary>
public sealed record AbsenceBatch(
    DateOnly From, DateOnly To, IReadOnlyList<AbsenceRecord> Absences, DateOnly? BalancesAsOf, IReadOnlyList<BalanceRecord>? Balances)
{
    /// <summary>
    /// Ручний файл видаляє «зниклі» відсутності лише для трудових відносин підрозділів області <c>org.import</c> того, хто завантажує
    /// (<c>null</c> — область «все»; адаптери заглушка й 1С — повний знімок джерела). Обмеження за «трудовими відносинами з файлу» не
    /// годиться: людина, чию єдину відпустку скасовано, у файлі не з'являється, і скасована відпустка лишилась би назавжди.
    /// </summary>
    public IReadOnlySet<Guid>? DeleteOnlyInDepartments { get; init; }
}

/// <summary>Параметри застосування пакета: <c>dryRun</c> — порахувати звіт і відкотити; <c>confirmDeletes</c> — підтвердження масового видалення.</summary>
public sealed record AbsenceApplyOptions(bool DryRun = false, bool ConfirmDeletes = false);

public sealed record AbsenceImportReport(
    Guid ImportId, string Source, DateOnly From, DateOnly To, int Created, int Updated, int Unchanged, int Deleted, int BalancesLoaded,
    DateOnly? BalancesAsOf, IReadOnlyList<ImportError> Errors, int BalancesDeleted = 0, bool DryRun = false, bool ConfirmationRequired = false)
{
    public int Processed => Created + Updated;
    public int Failed => Errors.Count;
}

/// <summary>
/// Порт джерела відсутностей (ADR-0011): усі адаптери (файл, заглушка, 1С) віддають <see cref="AbsenceBatch"/>, а записує його один
/// <c>AbsenceBatchApplier</c>. Внутрішній порт Org: ним користується лише Org, у Contracts його немає.
/// </summary>
internal interface IAbsenceSource
{
    /// <summary>Ім'я адаптера в конфігурації <c>Org:Absences:Adapter</c> (<c>stub</c>, <c>onec</c>).</summary>
    string Name { get; }

    /// <summary>Джерело трудових відносин Org (<c>org.employment.source</c>), до яких належать відсутності пакета.</summary>
    string Source { get; }

    Task<AbsenceBatch> Fetch(DateOnly from, DateOnly to, CancellationToken ct);
}

/// <summary>Імена адаптерів і середовища, у яких дозволена заглушка.</summary>
public static class AbsenceAdapters
{
    public const string Stub = "stub";
    public const string OneC = "onec";

    /// <summary>Заглушка з вигаданими даними дозволена лише тут (CI позначає себе середовищем <c>CI</c>; інтеграційні тести — <c>Testing</c>).</summary>
    public static readonly IReadOnlyList<string> StubEnvironments = ["Local", "CI", "Testing"];

    /// <summary>
    /// Заглушка вимагає обох умов: середовище з <see cref="StubEnvironments"/> і явний прапорець <c>Org:Absences:AllowStub=true</c>, який
    /// є лише в конфігурації Local і Testing (<c>appsettings.Local.json</c>, налаштування тестового хоста). Назва середовища сама не
    /// достатня: помилково названа <c>Local</c> машина без прапорця не отримає вигаданих даних.
    /// </summary>
    public static bool AllowStubFlag(IConfiguration configuration) =>
        string.Equals(configuration["Org:Absences:AllowStub"]?.Trim(), "true", StringComparison.OrdinalIgnoreCase);

    public static bool StubAllowed(string environment, bool allowStubFlag = false) =>
        allowStubFlag && StubEnvironments.Contains(environment, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Перевірка конфігурації адаптера. Заглушка поза Local/CI/Testing — помилка (вигадані дані не повинні потрапити на PredProd/Prod);
    /// невідомий адаптер — помилка; <c>onec</c> поки не реалізовано (помилка, якщо джобу ввімкнено).
    /// </summary>
    public static void Validate(string? adapter, string environment, bool syncEnabled, bool allowStubFlag = false)
    {
        if (string.IsNullOrWhiteSpace(adapter)) return;
        switch (adapter.Trim().ToLowerInvariant())
        {
            case Stub:
                if (!StubAllowed(environment, allowStubFlag))
                    throw new InvalidOperationException(
                        $"Org:Absences:Adapter=stub дозволений лише в середовищах {string.Join(", ", StubEnvironments)} і з Org:Absences:AllowStub=true (є лише в конфігурації Local і Testing), а не в «{environment}»: вигадані дані не повинні потрапити в робоче середовище.");
                break;
            case OneC:
                if (syncEnabled)
                    throw new InvalidOperationException("Org:Absences:Adapter=onec: адаптер 1С ще не реалізовано (Q-11, Q-57); вимкніть тогл org.absence-sync.");
                break;
            default:
                throw new InvalidOperationException($"Org:Absences:Adapter: невідомий адаптер «{adapter}» (stub або onec).");
        }
    }
}
