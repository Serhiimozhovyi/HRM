namespace Hrm.Modules.Org.Contracts;

// ---- Факти для знімків HR-метрик (Reports, ADR-0022, TDD «HR-метрики й ФОП»): лише ідентифікатори, коди, дати й лічильники.
// ---- Без імен, окладів, видів відсутностей і військових даних. Прав не перевіряють: викликач — джоба знімків.

/// <summary>Типи зайнятості з 1С (колонка імпорту <c>employment_type</c>, «припущення — підтвердити», Q-165).</summary>
public static class EmploymentTypes
{
    public const string Main = "main";
    public const string InternalPartTime = "internal_part_time";
    public const string ExternalPartTime = "external_part_time";
    public const string Seasonal = "seasonal";
    public const string Other = "other";

    public static readonly IReadOnlyList<string> All = [Main, InternalPartTime, ExternalPartTime, Seasonal, Other];
}

/// <summary>
/// Трудові відносини з вимірами на поточний стан Org: штатна одиниця, підрозділ, посада й підприємство за поточною прив'язкою, FTE, дати, тип
/// зайнятості й нормалізована підстава звільнення 1С. Без окладу й ПІБ. <see cref="FirstStart"/> — найраніший початок відносин особи за всю історію
/// Org (не лише у вікні запиту): стаж не залежить від того, яке вікно місяців будується.
/// </summary>
public sealed record MetricSpan(
    Guid EmploymentId, Guid PersonId, Guid StaffingUnitId, Guid DepartmentId, Guid PositionId, Guid EnterpriseId, decimal Fte,
    DateOnly Start, DateOnly? End, string? EmploymentType, string? ExitBasis, DateOnly? FirstStart = null);

/// <summary>Сторінка відносин за особами (keyset за id особи): усі відносини однієї особи — на одній сторінці.</summary>
public sealed record MetricSpanPage(IReadOnlyList<MetricSpan> Items, Guid? NextAfterPersonId);

/// <summary>Штатна одиниця на поточний стан: підрозділ, посада, кількість ставок (без окладу).</summary>
public sealed record MetricStaffingUnit(Guid Id, Guid DepartmentId, Guid PositionId, decimal Rate);

/// <summary>Підрозділ: підприємство, батьківський, назва й матеріалізований шлях (<c>/id/id/</c>, id без дефісів).</summary>
public sealed record MetricDepartment(Guid Id, Guid EnterpriseId, Guid? ParentId, string Name, string Path);

/// <summary>
/// Посада: назва, категорія й функція (розрізи метрик). <see cref="FunctionName"/> — назва функції для показу (Q-174); <see cref="Grade"/> — грейд посади (Q-173).
/// Обидва — якщо файл їх дав. <see cref="Source"/> — джерело посади: грейди різних джерел не зіставляються.
/// </summary>
public sealed record MetricPosition(Guid Id, string Name, string? Category, string? Function, string? FunctionName = null, string? Grade = null, string Source = "");

public static class MetricPositions
{
    /// <summary>
    /// Назви функцій за кодом: кодів без назви тут немає — показують код. Якщо файл дав одному коду різні назви, береться найчастіша (за рівної
    /// частоти — перша за абеткою), щоб показ не залежав від порядку рядків.
    /// </summary>
    public static IReadOnlyDictionary<string, string> FunctionNames(this IEnumerable<MetricPosition> positions) =>
        positions.Where(p => p.Function is { Length: > 0 } && p.FunctionName is { Length: > 0 }).GroupBy(p => p.Function!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.GroupBy(p => p.FunctionName!, StringComparer.Ordinal).OrderByDescending(n => n.Count()).ThenBy(n => n.Key, StringComparer.Ordinal).First().Key,
                StringComparer.OrdinalIgnoreCase);
}

/// <summary>Підприємство: назва, сегмент і кластер (Q-291; null — «не визначено»).</summary>
public sealed record MetricEnterprise(Guid Id, string Name, string? Segment, string? Cluster = null);

/// <summary>
/// Факти Org для щомісячних знімків Reports. Відносини читаються сторінками за id особи, щоб звільнення (<c>IsLeaving</c>) і справжній прийом
/// (<c>RealHires</c>) бачили всі відносини особи на одній сторінці.
/// </summary>
public interface IMetricFacts
{
    /// <summary>
    /// Відносини осіб, що перетинають [<paramref name="from"/> − 1 день, <paramref name="to"/> + 1 день] (сусідні дні потрібні, щоб відрізнити переведення від
    /// звільнення й прийому), сторінками до <paramref name="take"/> осіб після <paramref name="afterPersonId"/>.
    /// </summary>
    Task<MetricSpanPage> ListSpans(DateOnly from, DateOnly to, Guid? afterPersonId, int take, CancellationToken ct = default);

    Task<IReadOnlyList<MetricStaffingUnit>> ListStaffingUnits(CancellationToken ct = default);

    Task<IReadOnlyList<MetricDepartment>> ListDepartments(CancellationToken ct = default);

    Task<IReadOnlyList<MetricPosition>> ListPositions(CancellationToken ct = default);

    Task<IReadOnlyList<MetricEnterprise>> ListEnterprises(CancellationToken ct = default);
}

/// <summary>
/// Відсутності трудових відносин за місяць без видів і дат: <see cref="AbsentDays"/> — різні дні підтверджених відсутностей у місяці (до
/// <c>today</c> для поточного); <see cref="LongAtMonthEnd"/> — на кінець місяця (для поточного — на сьогодні) триває довга відсутність (не коротша
/// за поріг днів) або декрет.
/// </summary>
public sealed record MonthAbsence(Guid EmploymentId, DateOnly Month, int AbsentDays, bool LongAtMonthEnd);

/// <summary>Сторінка відсутностей за трудовими відносинами (keyset за id відносин).</summary>
public sealed record MonthAbsencePage(IReadOnlyList<MonthAbsence> Items, Guid? NextAfterEmploymentId);

public interface IAbsenceFacts
{
    /// <summary>
    /// Дні підтверджених відсутностей за трудовими відносинами й місяцями [<paramref name="from"/>, <paramref name="to"/>] (перші числа місяців), до
    /// <paramref name="take"/> відносин на сторінку. Відсутності, що перекриваються, рахуються один раз. Кінцем поточного місяця вважається
    /// <paramref name="today"/>. Довга — не коротша за <paramref name="longAbsenceDays"/> днів або декрет.
    /// </summary>
    Task<MonthAbsencePage> ListAbsenceDays(
        DateOnly from, DateOnly to, DateOnly today, int longAbsenceDays, Guid? afterEmploymentId, int take, CancellationToken ct = default);
}
