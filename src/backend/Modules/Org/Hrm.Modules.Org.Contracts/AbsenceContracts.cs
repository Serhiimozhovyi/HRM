namespace Hrm.Modules.Org.Contracts;

// ---- Відсутності працівників (TDD «Кабінет керівника, зріз 2»): лише вид із п'яти й дати. Без причин, діагнозів, коду виду 1С,
// ---- військового обліку, окладів і дат народження. Військова служба зберігається як «інша відсутність» (other).

/// <summary>Види відсутності. Код виду з 1С і причина не зберігаються: мапа в Settings <c>org.absence-kind-map</c> зводить їх до цих п'яти.</summary>
public static class AbsenceKinds
{
    public const string AnnualLeave = "annual_leave";
    public const string UnpaidLeave = "unpaid_leave";
    public const string SickLeave = "sick_leave";

    /// <summary>Вагітність, пологи, догляд за дитиною.</summary>
    public const string MaternityLeave = "maternity_leave";
    public const string Other = "other";

    public static readonly IReadOnlyList<string> All = [AnnualLeave, UnpaidLeave, SickLeave, MaternityLeave, Other];

    public static bool IsKnown(string kind) => All.Contains(kind);

    /// <summary>Пріоритет виду для особи з кількома відсутностями в один день: декрет &gt; лікарняний &gt; відпустка &gt; без збереження &gt; інша. Більше — важливіше.</summary>
    public static int Priority(string kind) => kind switch
    {
        MaternityLeave => 5,
        SickLeave => 4,
        AnnualLeave => 3,
        UnpaidLeave => 2,
        _ => 1
    };
}

/// <summary>Кількість відсутніх за видами (різні особи, пріоритет виду за <see cref="AbsenceKinds.Priority"/>).</summary>
public sealed record PresenceByKind(int Annual, int Unpaid, int Sick, int Maternity, int Other);

/// <summary>Стан працівників на день: Working = Headcount − Absent. Враховує лише підтверджені відсутності.</summary>
public sealed record PresenceStats(int Headcount, int Working, int Absent, PresenceByKind ByKind);

public sealed record AbsenceInterval(string Kind, DateOnly Start, DateOnly End, bool Planned);

/// <summary>Людина з відсутностями в діапазоні; <see cref="AnnualDaysLeft"/> — залишок щорічної відпустки з останнього знімка.</summary>
public sealed record TeamAbsenceRow(
    Guid PersonId, string FullName, Guid DepartmentId, string DepartmentName, string PositionName,
    IReadOnlyList<AbsenceInterval> Intervals, decimal? AnnualDaysLeft);

/// <summary><see cref="PeopleTotal"/> — усіх людей з відсутностями в діапазоні; <see cref="Truncated"/> — у <see cref="Rows"/> лише перші <c>take</c>.</summary>
public sealed record AbsenceCalendar(IReadOnlyList<TeamAbsenceRow> Rows, DateOnly? BalanceAsOf, int PeopleTotal, bool Truncated);

/// <summary>
/// Правило конфлікту графіка (Q-60): група (підрозділ, посада) з не менше <see cref="MinGroupSize"/> працівників не в декреті; день
/// конфліктний, якщо відсутніх (планових і підтверджених, усіх видів, крім декрету) не менше
/// max(<see cref="MinAbsent"/>, ⌈розмір × <see cref="Percent"/> / 100⌉).
/// </summary>
public sealed record AbsenceOverlapRule(int MinGroupSize, int Percent)
{
    public const int MinAbsent = 2;

    public int Threshold(int groupSize) => Math.Max(MinAbsent, (int)(((long)groupSize * Percent + 99) / 100));
}

/// <summary>Період конфлікту: найбільше відсутніх (<see cref="PeakAbsent"/>) із <see cref="GroupSize"/> працівників групи в найгостріший день.</summary>
public sealed record OverlapPeriod(
    Guid DepartmentId, string DepartmentName, string PositionName, DateOnly From, DateOnly To, int PeakAbsent, int GroupSize);

/// <summary>
/// Охоплення імпортом відсутностей: <see cref="CoveredDepartmentIds"/> — підрозділи, чиє джерело має імпорт; <see cref="TotalDepartments"/> —
/// усього підрозділів запиту; <see cref="ImportedAt"/> — найстаріший з останніх імпортів покритих джерел (null, якщо покритих немає).
/// </summary>
public sealed record AbsenceCoverage(IReadOnlyList<Guid> CoveredDepartmentIds, int TotalDepartments, DateTimeOffset? ImportedAt)
{
    public bool HasAnyImport => CoveredDepartmentIds.Count > 0;

    /// <summary>Імпорт є не для всіх підрозділів запиту: цифри неповні.</summary>
    public bool Partial => CoveredDepartmentIds.Count < TotalDepartments;
}

/// <summary>Поточна підтверджена відсутність особи: вид і останній день (включно).</summary>
public sealed record CurrentAbsence(Guid PersonId, string Kind, DateOnly Until);

/// <summary>Вихід із довгої підтвердженої відсутності: <see cref="ReturnOn"/> = end_date + 1.</summary>
public sealed record AbsenceReturn(Guid PersonId, string FullName, string DepartmentName, string PositionName, DateOnly ReturnOn);

/// <summary>Люди із залишком щорічної відпустки не менше порога; <see cref="AsOf"/> — дата знімка (null, якщо залишків не завантажено).</summary>
public sealed record BalanceCount(int People, DateOnly? AsOf);

/// <summary>
/// Навантаження підрозділу (різні особи, активні на день): <see cref="FrequentSick"/> — з кількістю окремих підтверджених лікарняних не меншою за поріг
/// (продовження без перерви — один лікарняний); <see cref="BalanceKnown"/> — із завантаженим залишком відпустки, <see cref="BalanceAbove"/> — з них із
/// залишком не менше порога. Без імен, дат і причин.
/// </summary>
public sealed record DepartmentStrain(Guid DepartmentId, int People, int FrequentSick, int BalanceKnown, int BalanceAbove);

/// <summary>
/// Читання відсутностей для кабінету керівника. Як <see cref="IOrgOverview"/>: прав не перевіряє, викликач передає вже перевірені
/// <c>departmentIds</c>. Належність до області — за трудовими відносинами відсутності.
/// </summary>
public interface IAbsenceOverview
{
    /// <summary>Чисельність і відсутні за видами на день (лише підтверджені відсутності, трудові відносини активні на день).</summary>
    Task<PresenceStats> GetPresence(IReadOnlyCollection<Guid> departmentIds, DateOnly date, CancellationToken ct = default);

    /// <summary>
    /// Люди з відсутностями (планові й підтверджені) в [from, to]; сортування за шляхом підрозділу й ПІБ; <paramref name="take"/> до 500.
    /// <paramref name="personId"/> — лише ця особа (картка працівника).
    /// </summary>
    Task<AbsenceCalendar> ListAbsences(
        IReadOnlyCollection<Guid> departmentIds, DateOnly from, DateOnly to, int take, CancellationToken ct = default, Guid? personId = null);

    /// <summary>Конфлікти графіка: зливаються сусідні конфліктні дні однієї групи. Діапазон до 400 днів.</summary>
    Task<IReadOnlyList<OverlapPeriod>> GetOverlaps(
        IReadOnlyCollection<Guid> departmentIds, DateOnly from, DateOnly to, AbsenceOverlapRule rule, CancellationToken ct = default);

    /// <summary>
    /// Поточні підтверджені відсутності осіб на день (лише для осіб сторінки «Команди»), лише за трудовими відносинами в
    /// <paramref name="departmentIds"/>: відсутність за сумісництвом у чужому підрозділі не показується.
    /// </summary>
    Task<IReadOnlyList<CurrentAbsence>> CurrentAbsences(
        IReadOnlyCollection<Guid> personIds, IReadOnlyCollection<Guid> departmentIds, DateOnly date, CancellationToken ct = default);

    /// <summary>
    /// Для яких підрозділів є імпорт відсутностей: джерело підрозділу має завершений імпорт набору <c>absences</c>, окрім запуску, де
    /// нічого не оброблено й були лише помилки. Метрики відсутностей рахуються лише за покритими підрозділами.
    /// </summary>
    Task<AbsenceCoverage> GetCoverage(IReadOnlyCollection<Guid> departmentIds, CancellationToken ct = default);

    /// <summary>Виходи з підтверджених відсутностей тривалістю від <paramref name="minDays"/> днів, якщо день виходу в [from, to].</summary>
    Task<IReadOnlyList<AbsenceReturn>> ListReturns(
        IReadOnlyCollection<Guid> departmentIds, DateOnly from, DateOnly to, int minDays, CancellationToken ct = default);

    /// <summary>
    /// Лічильники навантаження за власними працівниками кожного підрозділу (без підпорядкованих): накопичена відпустка й часті лікарняні за
    /// [<paramref name="from"/>, <paramref name="asOf"/>]. Лише кількості; малі групи приховує викликач. Підрозділ без працівників у відповіді відсутній.
    /// </summary>
    Task<IReadOnlyList<DepartmentStrain>> GetStrain(
        IReadOnlyCollection<Guid> departmentIds, DateOnly from, DateOnly asOf, int frequentSickLeaves, decimal balanceDays, CancellationToken ct = default);

    /// <summary>Працівники з активними на <paramref name="asOf"/> трудовими відносинами й залишком щорічної відпустки не менше <paramref name="days"/>.</summary>
    Task<BalanceCount> CountBalanceAbove(IReadOnlyCollection<Guid> departmentIds, decimal days, DateOnly asOf, CancellationToken ct = default);
}

/// <summary>Результат запуску джоби синхронізації відсутностей (<see cref="IAbsenceJobs.Sync"/>).</summary>
public sealed record AbsenceSyncResult(bool Ran, int Created, int Updated, int Deleted, int Failed, string? Skipped);

/// <summary>Фонові задачі відсутностей для Worker: синхронізація через порт (адаптер з конфігурації) і ретенція.</summary>
public interface IAbsenceJobs
{
    /// <summary>
    /// Один запуск — одна транзакція й один <c>import_run</c> (<c>dataset = absences</c>). Помилка адаптера пишеться в <c>import_run</c>
    /// без завершення й у журнал; попередні дані лишаються. Адаптера немає в конфігурації — пропуск.
    /// </summary>
    Task<AbsenceSyncResult> Sync(CancellationToken ct = default);

    /// <summary>Видаляє відсутності, що закінчились раніше за <c>org.absence-retention-months</c> (24 міс). Повертає кількість.</summary>
    Task<int> PurgeExpired(CancellationToken ct = default);
}
