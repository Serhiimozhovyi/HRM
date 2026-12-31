using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;

namespace Hrm.Modules.Org.Contracts;

/// <summary>Коди прав Org, які перевіряють інші модулі (оклад у заявках і вакансіях рекрутингу).</summary>
public static class OrgPermissionCodes
{
    /// <summary>Оклад штатної одиниці (і похідних заявок/вакансій) — лише в підрозділах області цього права; інакше <c>null</c>.</summary>
    public const string SalaryRead = "org.salary.read";
}

public sealed record StaffingUnitInfo(
    Guid Id, Guid DepartmentId, string DepartmentName, string PositionName,
    [property: Sensitive] decimal? Salary, decimal Rate, Guid? ManagerPersonId, string? ManagerName)
{
    // Автоматичний ToString запису надрукував би оклад.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Id = ").Append(Id);
        return true;
    }

    /// <summary>Посада штатної одиниці (довідник Org); додано в зрізі 4 з <c>init</c>, щоб не ламати позиційних викликачів.</summary>
    public Guid? PositionId { get; init; }

    /// <summary>Підприємство підрозділу: анкета кандидата підставляє його сама.</summary>
    public string? EnterpriseName { get; init; }
}

public interface IOrgDirectory
{
    Task<StaffingUnitInfo?> GetStaffingUnit(Guid staffingUnitId, CancellationToken ct = default);

    Task<bool> DepartmentExists(Guid departmentId, CancellationToken ct = default);

    /// <summary>Назва посади за id (довідник Org); null, якщо посади немає.</summary>
    Task<string?> GetPositionName(Guid positionId, CancellationToken ct = default);

    /// <summary>Підрозділ і всі дочірні (за матеріалізованим шляхом).</summary>
    Task<IReadOnlyList<Guid>> GetSubtree(Guid departmentId, CancellationToken ct = default);

    /// <summary>Підрозділ і всі батьківські аж до кореня.</summary>
    Task<IReadOnlyList<Guid>> GetAncestors(Guid departmentId, CancellationToken ct = default);

    /// <summary>Усі підрозділи підприємства, до якого належить підрозділ.</summary>
    Task<IReadOnlyList<Guid>> GetEnterpriseDepartments(Guid departmentId, CancellationToken ct = default);
}

[IntegrationEvent("org.imported")]
public sealed record OrgImported(Guid ImportId, string Source, int Processed, int Failed) : IIntegrationEvent;

/// <summary>
/// «Майбутній працівник» (RFC, розділ 2): особа з джерелом <c>hrm</c>, створена з перевіреної анкети кандидата, поки
/// 1С не знає її. Команда ідемпотентна за <see cref="SourceRef"/> (id анкети). Відкритий РНОКПП в Org не передається й
/// не зберігається: лише blind index (HMAC), за яким синхронізація з 1С зв'яже особу. Якщо особа з тим самим
/// <see cref="TaxIdHash"/> уже є, але з іншим джерелом чи <see cref="SourceRef"/>, особа не створюється й не зв'язується
/// автоматично: результат — конфлікт, який розбирає кадровик.
/// </summary>
public sealed record RegisterFutureEmployeeCommand(
    string SourceRef, string LastName, string FirstName, string? MiddleName, string? Email, string? TaxIdHash)
    : ICommand<FutureEmployeeRegistration>;

/// <summary>
/// Результат <see cref="RegisterFutureEmployeeCommand"/>: <see cref="PersonId"/> — особа цієї анкети (створена або наявна
/// за SourceRef); <see cref="Conflict"/> — РНОКПП уже належить іншій особі, нічого не створено.
/// </summary>
public sealed record FutureEmployeeRegistration(Guid? PersonId, bool Conflict);

public static class OrgSources
{
    /// <summary>Значення <c>source</c> для осіб, створених у HRM.</summary>
    public const string Hrm = "hrm";
}

public sealed record EmployeeCard(
    Guid PersonId, string FullName, Guid? EnterpriseId, string? EnterpriseName, string? DepartmentName, string? PositionName);

public sealed record EmployeeSearchHit(
    Guid PersonId, string FullName, string? EnterpriseName, string? DepartmentName, string? PositionName);

/// <summary>Результат пошуку в області: основне чинне призначення (<see cref="DepartmentId"/> null — чинного призначення немає).</summary>
public sealed record ScopedEmployeeHit(Guid PersonId, string FullName, Guid? DepartmentId, string? DepartmentName, string? PositionName);

/// <summary>
/// Трудові відносини особи з копії 1С без окладу (звільнення, Onboarding). <see cref="EndDate"/> — дата закінчення з імпорту;
/// <see cref="PersonId"/> додано для пошуку за id трудових відносин.
/// </summary>
public sealed record EmploymentInfo(
    Guid EmploymentId, Guid DepartmentId, string DepartmentName, Guid StaffingUnitId, Guid? PositionId, string PositionName,
    DateOnly StartDate, DateOnly? EndDate, Guid PersonId);

/// <summary>Підприємство й усі його підрозділи (для порівняння з областю видимості).</summary>
public sealed record EnterpriseInfo(Guid Id, string Name, IReadOnlyList<Guid> DepartmentIds);

/// <summary>
/// Картка працівника з копії 1С (ПІБ, підприємство, підрозділ, посада) для модулів, яким потрібен довідковий знімок
/// (Psychology). Лише читання; Org не знає, хто й навіщо питає.
/// </summary>
public interface IEmployeeDirectory
{
    /// <summary>Пошук за ПІБ (підрядок, без урахування регістру); найновіше призначення. Порожній результат для коротшого за 3 символи запиту.</summary>
    Task<IReadOnlyList<EmployeeSearchHit>> Search(string query, int limit, CancellationToken ct = default);

    /// <summary>
    /// Пошук за ПІБ в області викликача: лише особи, чиє основне чинне на <paramref name="today"/> призначення (найпізніший початок, як у
    /// <c>IEmploymentFacts.GetPlacements</c>) у <paramref name="departmentIds"/>; <c>null</c> — без обмеження (разом з особами без чинного
    /// призначення). Ліміт (1…50) застосовується після фільтра області; запитів до БД — сталі (без запиту на кожну особу).
    /// </summary>
    Task<IReadOnlyList<ScopedEmployeeHit>> SearchInDepartments(string query, IReadOnlyCollection<Guid>? departmentIds, DateOnly today, int limit, CancellationToken ct = default);

    Task<EmployeeCard?> GetCard(Guid personId, CancellationToken ct = default);

    Task<IReadOnlyList<EnterpriseInfo>> ListEnterprises(CancellationToken ct = default);

    /// <summary>Усі трудові відносини особи (від найновіших) без окладу; без перевірки прав: викликач сам перевіряє область.</summary>
    Task<IReadOnlyList<EmploymentInfo>> GetEmployments(Guid personId, CancellationToken ct = default);

    /// <summary>Трудові відносини за id (null, якщо немає).</summary>
    Task<EmploymentInfo?> GetEmployment(Guid employmentId, CancellationToken ct = default);

    /// <summary>Трудові відносини за id пакетом, одним запитом (відсутні пропускаються); без окладу й перевірки прав.</summary>
    Task<IReadOnlyList<EmploymentInfo>> GetEmploymentsByIds(IReadOnlyCollection<Guid> employmentIds, CancellationToken ct = default);

    /// <summary>Особи джерела за зовнішнім ключем (<c>person.source</c>, <c>person.ext_ref</c>); відсутні в результаті пропускаються.</summary>
    Task<IReadOnlyList<PersonRef>> FindPersonsByExtRef(string source, IReadOnlyCollection<string> extRefs, CancellationToken ct = default);

    /// <summary>Картки осіб пакетом (ПІБ, чинне підприємство, підрозділ і посада; без чинних відносин — лише ПІБ). Відсутні особи пропускаються.</summary>
    Task<IReadOnlyList<EmployeeCard>> GetCards(IReadOnlyCollection<Guid> personIds, CancellationToken ct = default);

    /// <summary>Особи джерела сторінками за id (keyset): для заглушок і звірок. Без ПІБ.</summary>
    Task<IReadOnlyList<PersonRefWithId>> ListPersonRefs(string source, Guid? afterPersonId, int take, CancellationToken ct = default);

    /// <summary>Особи за робочим email: лише точний збіг без урахування регістру (ключ учня LMS); відсутні пропускаються.</summary>
    Task<IReadOnlyList<PersonEmailRef>> FindPersonsByEmail(IReadOnlyCollection<string> emails, CancellationToken ct = default);

    /// <summary>Ключі учня LMS осіб (джерело, зовнішній ключ, email): лише для відправлення в LMS; без ПІБ.</summary>
    Task<IReadOnlyList<PersonContact>> GetContacts(IReadOnlyCollection<Guid> personIds, CancellationToken ct = default);

    /// <summary>
    /// Записи довідника Org джерела за зовнішніми ключами (<see cref="OrgRefKinds"/>: посада, підприємство чи підрозділ; напр. імпорти Compensation).
    /// Відсутні в результаті пропускаються; невідомий вид — порожньо.
    /// </summary>
    Task<IReadOnlyList<OrgExtRef>> FindByExtRef(string source, string kind, IReadOnlyCollection<string> extRefs, CancellationToken ct = default);

    /// <summary>Усі записи довідника Org джерела заданого виду (посади, підприємства чи підрозділи; довідники малі): для заглушок з вигаданими даними.</summary>
    Task<IReadOnlyList<OrgExtRef>> ListExtRefs(string source, string kind, CancellationToken ct = default);
}

/// <summary>Види довідників Org для пошуку за зовнішнім ключем.</summary>
public static class OrgRefKinds
{
    public const string Position = "position";
    public const string Enterprise = "enterprise";

    /// <summary>Підрозділ (бюджет і нарахування ФОП, Compensation).</summary>
    public const string Department = "department";
}

/// <summary>Запис довідника Org за зовнішнім ключем джерела.</summary>
public sealed record OrgExtRef(string ExtRef, Guid Id);

public sealed record PersonRefWithId(Guid PersonId, string ExtRef);

/// <summary>Особа за email (у нижньому регістрі).</summary>
public sealed record PersonEmailRef(string Email, Guid PersonId);

/// <summary>Ключі особи для зіставлення з обліковим записом зовнішньої системи.</summary>
public sealed record PersonContact(Guid PersonId, string Source, string ExtRef, string? Email);

/// <summary>Особа за зовнішнім ключем джерела.</summary>
public sealed record PersonRef(string ExtRef, Guid PersonId);

// ---- Огляд для кабінету керівника (TDD «Кабінет керівника, зріз 1»): без окладів, ФОП, РНОКПП, email і військового обліку ----

/// <summary>
/// Укомплектованість за підрозділом і посадою. <see cref="PlannedRate"/> = Σ ставок штатних одиниць; <see cref="FilledFte"/> =
/// Σ min(ставка одиниці, Σ FTE активних трудових відносин одиниці) — перезаповнена одиниця не приховує вакантну;
/// <see cref="People"/> — різні особи з активними трудовими відносинами.
/// </summary>
public sealed record StaffingRow(
    Guid DepartmentId, string DepartmentName, Guid PositionId, string PositionName, decimal PlannedRate, decimal FilledFte, int People);

public sealed record DepartmentNode(Guid Id, Guid? ParentId, string Name, string Path, string? HeadName);

/// <summary>Працівник підрозділу: <see cref="CompanyStartDate"/> — найраніший початок трудових відносин особи (без розривів).</summary>
public sealed record EmployeeRow(
    Guid PersonId, string FullName, Guid DepartmentId, string DepartmentName, string PositionName, DateOnly StartDate, DateOnly CompanyStartDate);

public sealed record EmployeePage(IReadOnlyList<EmployeeRow> Items, string? NextCursor);

/// <summary>Середній стаж у роках (один знак); null, якщо немає жодного працівника.</summary>
public sealed record TenureStats(decimal? CompanyYears, decimal? PositionYears, int People);

/// <summary>
/// Плинність за період. <see cref="Left"/> — звільнені (трудові відносини в підрозділах закінчились у періоді, а наступного дня в
/// особи немає активних трудових відносин у жодному підрозділі: переведення не рахуємо). <see cref="AverageHeadcount"/> — середнє з
/// кількості працівників на кінець кожного місяця періоду. Рання плинність: когорта — особи зі справжнім прийомом (немає
/// активних трудових відносин у жодному підрозділі напередодні: переведення й друге сумісництво не прийом) у вікні
/// [to − earlyLeaveDays − 12 міс, to − earlyLeaveDays], одна особа — один раз (найраніший прийом); <see cref="EarlyLeft"/> —
/// ті, хто вибув не пізніше ніж за <c>earlyLeaveDays</c> від прийому. Відсотки — один знак; null, якщо знаменник 0.
/// </summary>
public sealed record TurnoverStats(
    int Left, decimal AverageHeadcount, int EarlyCohort, int EarlyLeft, decimal? TurnoverPercent, decimal? EarlyTurnoverPercent);

/// <summary>
/// Давність даних оргструктури області: найстаріший з останніх завершених імпортів за джерелами підрозділів області (MIN із
/// MAX за джерелом). null, якщо хоч для одного джерела області імпорту не було. Назву джерела (файл, база 1С) не віддаємо.
/// </summary>
public sealed record DataFreshness(DateTimeOffset? ImportedAt)
{
    /// <summary>Чи був хоч один імпорт набору для джерел області (порожній стан без жодного імпорту відрізняється від «давність невідома»).</summary>
    public bool HasAnyImport { get; init; }
}

/// <summary>Набір даних копії 1С: давність показуємо окремо для кожного (структура рідше, відсутності щодня).</summary>
public enum OrgDataset
{
    Structure = 0,
    Absences = 1
}

public enum EmploymentDeadlineKind
{
    ProbationEnd,
    ContractEnd
}

/// <summary>Строк трудових відносин: кінець випробувального терміну чи строкового договору (без причин і оплати).</summary>
public sealed record EmploymentDeadline(
    Guid PersonId, string FullName, string DepartmentName, string PositionName, EmploymentDeadlineKind Kind, DateOnly Date);

/// <summary>Усе, що кабінет рахує за активними трудовими відносинами, за один прохід по них: укомплектованість, чисельність і стаж.</summary>
public sealed record OrgOverviewSnapshot(IReadOnlyList<StaffingRow> Staffing, int Headcount, TenureStats Tenure);

/// <summary>Допустимий поріг «ранньої» плинності, днів: поза межами <c>GetTurnover</c> відхиляє значення (викликач підставляє значення за замовчуванням).</summary>
public static class TurnoverLimits
{
    public const int MinEarlyLeaveDays = 1;
    public const int MaxEarlyLeaveDays = 365;
}

/// <summary>
/// Читання Org для кабінету керівника. Викликається без перевірки прав, як <see cref="IApplicationDirectory"/>-подібні довідники:
/// викликач передає вже перевірені <c>departmentIds</c>. Модель Org попередня, поки немає реального вивантаження з 1С.
/// </summary>
public interface IOrgOverview
{
    /// <summary>Рядки укомплектованості станом на <paramref name="asOf"/> (активні: початок ≤ дати, кінець порожній або ≥ дати).</summary>
    Task<IReadOnlyList<StaffingRow>> GetStaffing(IReadOnlyCollection<Guid> departmentIds, DateOnly asOf, CancellationToken ct = default);

    /// <summary>Кількість різних осіб з активними трудовими відносинами в підрозділах.</summary>
    Task<int> GetHeadcount(IReadOnlyCollection<Guid> departmentIds, DateOnly asOf, CancellationToken ct = default);

    /// <summary>Дерево підрозділів із переліку; <c>null</c> — усі підрозділи (для області «все»). Порядок за матеріалізованим шляхом.</summary>
    Task<IReadOnlyList<DepartmentNode>> GetDepartmentTree(IReadOnlyCollection<Guid>? departmentIds, CancellationToken ct = default);

    /// <summary>Укомплектованість, чисельність і стаж за один запит активних трудових відносин (головна кабінету).</summary>
    Task<OrgOverviewSnapshot> GetSnapshot(IReadOnlyCollection<Guid> departmentIds, DateOnly asOf, CancellationToken ct = default);

    /// <summary>
    /// Працівники (одна особа — один рядок: чинні трудові відносини з найпізнішим початком); keyset у БД за (шлях підрозділу, прізвище,
    /// ім'я, по батькові, id особи). Курсор містить ПІБ: це міжмодульний токен, клієнту його віддає лише викликач, захищеним. Некоректний
    /// курсор — <c>AppException</c> 400.
    /// </summary>
    Task<EmployeePage> ListEmployees(
        IReadOnlyCollection<Guid> departmentIds, DateOnly asOf, string? query, string? cursor, int take, CancellationToken ct = default);

    /// <summary>Той самий рядок, що в <see cref="ListEmployees"/>, для однієї особи; <c>null</c> — чинних трудових відносин у підрозділах немає.</summary>
    Task<EmployeeRow?> GetEmployee(Guid personId, IReadOnlyCollection<Guid> departmentIds, DateOnly asOf, CancellationToken ct = default);

    Task<TenureStats> GetTenure(IReadOnlyCollection<Guid> departmentIds, DateOnly asOf, CancellationToken ct = default);

    Task<TurnoverStats> GetTurnover(
        IReadOnlyCollection<Guid> departmentIds, DateOnly from, DateOnly to, int earlyLeaveDays, CancellationToken ct = default);

    /// <summary>
    /// <paramref name="departmentIds"/> = null — усі підрозділи. <paramref name="dataset"/> — набір даних, давність якого потрібна
    /// (імпорт <c>org.import_run</c> з цим набором за джерелами підрозділів).
    /// </summary>
    Task<DataFreshness> GetDataFreshness(
        IReadOnlyCollection<Guid>? departmentIds, OrgDataset dataset = OrgDataset.Structure, CancellationToken ct = default);

    /// <summary>
    /// Кінець випробувального терміну й строкового договору в [<paramref name="from"/>, <paramref name="to"/>] для активних на
    /// <paramref name="from"/> трудових відносин підрозділів. Сортування за датою, ПІБ.
    /// </summary>
    Task<IReadOnlyList<EmploymentDeadline>> ListEmploymentDeadlines(
        IReadOnlyCollection<Guid> departmentIds, DateOnly from, DateOnly to, CancellationToken ct = default);
}
