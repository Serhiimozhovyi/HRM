using Hrm.Platform.Domain;

namespace Hrm.Modules.Org.Domain;

/// <summary>Зовнішній ключ запису: пара (Source, ExtRef). Source — база 1С або file:назва.</summary>
public abstract class ExternalEntity : Entity
{
    public string Source { get; protected set; } = "";
    public string ExtRef { get; protected set; } = "";
}

/// <summary>Хто задав кластер підприємства чи категорію посади (Q-291): значення з 1С перезаписує ручне, порожнє з 1С ручного не стирає.</summary>
public static class DimensionSources
{
    public const string Hrm = "hrm";
    public const string OneC = "1c";
}

public sealed class Enterprise : ExternalEntity
{
    public string Name { get; private set; } = "";
    public string? Edrpou { get; private set; }

    /// <summary>Сегмент бізнесу з 1С (розріз HR-метрик); порожньо — група <c>unknown</c>.</summary>
    public string? Segment { get; private set; }

    private Enterprise() { }

    public Enterprise(string source, string extRef, string name)
    {
        Source = source;
        ExtRef = extRef;
        Name = name;
    }

    public void SetSegment(string? segment) => Segment = segment;

    /// <summary>Кластер підприємств (розріз звіту обов'язкового навчання); порожньо — «не визначено».</summary>
    public string? Cluster { get; private set; }

    /// <summary><see cref="DimensionSources"/>; null — значення немає.</summary>
    public string? ClusterSource { get; private set; }

    /// <summary>Значення з імпорту (1С або її файл).</summary>
    public void ImportCluster(string? cluster) => (Cluster, ClusterSource) = OrgDimension.Imported(cluster, Cluster, ClusterSource);

    /// <summary>Ручне значення HR; null — прибрати. False — значення веде 1С.</summary>
    public bool SetCluster(string? cluster)
    {
        if (ClusterSource == DimensionSources.OneC) return false;
        (Cluster, ClusterSource) = (cluster, cluster is null ? null : DimensionSources.Hrm);
        return true;
    }
}

internal static class OrgDimension
{
    /// <summary>1С дала значення — воно; не дала — ручне лишається, а колишнє значення 1С зникає.</summary>
    public static (string? Value, string? Source) Imported(string? incoming, string? current, string? source) =>
        incoming is not null ? (incoming, DimensionSources.OneC) : source == DimensionSources.Hrm ? (current, source) : (null, null);
}

public sealed class Department : ExternalEntity
{
    public Guid EnterpriseId { get; private set; }
    public Guid? ParentId { get; private set; }
    public string Name { get; private set; } = "";

    /// <summary>Матеріалізований шлях: /id/id/…/ (id без дефісів).</summary>
    public string Path { get; private set; } = "/";

    public Guid? HeadPersonId { get; private set; }

    private Department() { }

    public Department(string source, string extRef, Guid enterpriseId, string name)
    {
        Source = source;
        ExtRef = extRef;
        EnterpriseId = enterpriseId;
        Name = name;
    }

    public void Update(Guid enterpriseId, string name, Guid? parentId)
    {
        EnterpriseId = enterpriseId;
        Name = name;
        ParentId = parentId;
    }

    public void SetPath(string path) => Path = path;
    public void SetHead(Guid? personId) => HeadPersonId = personId;

    public static string BuildPath(string parentPath, Guid id) => $"{parentPath}{id:N}/";
}

public sealed class Position : ExternalEntity
{
    public string Name { get; private set; } = "";
    public string? Category { get; private set; }

    /// <summary>Функція посади з 1С (розріз HR-метрик, критичні функції алертів); порожньо — група <c>unknown</c>.</summary>
    public string? Function { get; private set; }

    /// <summary><see cref="DimensionSources"/> категорії; null — категорії немає.</summary>
    public string? CategorySource { get; private set; }

    /// <summary>Назва функції з файлу оргструктури для показу; розріз рахується за кодом <see cref="Function"/>.</summary>
    public string? FunctionName { get; private set; }

    /// <summary>Грейд посади з файлу оргструктури; порожньо — грейда немає.</summary>
    public string? Grade { get; private set; }

    private Position() { }

    public Position(string source, string extRef, string name, string? category)
    {
        Source = source;
        ExtRef = extRef;
        Update(name, category);
    }

    public void Update(string name, string? category)
    {
        Name = name;
        (Category, CategorySource) = OrgDimension.Imported(category, Category, CategorySource);
    }

    /// <summary>Ручна категорія HR; null — прибрати. False — категорію веде 1С.</summary>
    public bool SetCategory(string? category)
    {
        if (CategorySource == DimensionSources.OneC) return false;
        (Category, CategorySource) = (category, category is null ? null : DimensionSources.Hrm);
        return true;
    }

    public void SetFunction(string? function) => Function = function;

    public void SetGrade(string? grade) => Grade = grade;

    public void SetFunctionName(string? name) => FunctionName = name;
}

public sealed class StaffingUnit : ExternalEntity
{
    public Guid DepartmentId { get; private set; }
    public Guid PositionId { get; private set; }
    public decimal Rate { get; private set; }
    [Sensitive] public decimal? Salary { get; private set; }

    private StaffingUnit() { }

    public StaffingUnit(string source, string extRef, Guid departmentId, Guid positionId, decimal rate, decimal? salary)
    {
        Source = source;
        ExtRef = extRef;
        Update(departmentId, positionId, rate, salary);
    }

    public void Update(Guid departmentId, Guid positionId, decimal rate, decimal? salary)
    {
        DepartmentId = departmentId;
        PositionId = positionId;
        Rate = rate;
        Salary = salary;
    }
}

/// <summary>Фізособа. Трудові відносини — окремо (Employment), як у ЗУП.</summary>
public sealed class Person : ExternalEntity
{
    [Sensitive] public string LastName { get; private set; } = "";
    [Sensitive] public string FirstName { get; private set; } = "";
    [Sensitive] public string? MiddleName { get; private set; }
    [Sensitive] public string? Email { get; private set; }

    [Sensitive] public string? TaxId { get; private set; }

    /// <summary>HMAC-SHA256 РНОКПП (blind index): зв'язок з 1С без відкритого значення. У осіб з 1С може бути порожнім.</summary>
    [Sensitive] public string? TaxIdHash { get; private set; }

    private Person() { }

    /// <summary>Особа, створена в HRM з анкети кандидата: відкритого РНОКПП немає, лише хеш.</summary>
    public static Person FutureEmployee(string sourceRef, string lastName, string firstName, string? middleName, string? email, string? taxIdHash)
        => new("hrm", sourceRef, lastName, firstName, middleName, email, null) { TaxIdHash = taxIdHash };

    public Person(string source, string extRef, string lastName, string firstName, string? middleName, string? email, string? taxId)
    {
        Source = source;
        ExtRef = extRef;
        Update(lastName, firstName, middleName, email, taxId);
    }

    public void Update(string lastName, string firstName, string? middleName, string? email, string? taxId)
    {
        LastName = lastName;
        FirstName = firstName;
        MiddleName = middleName;
        Email = email;
        TaxId = taxId;
    }

    public string FullName => string.Join(' ', new[] { LastName, FirstName, MiddleName }.Where(s => !string.IsNullOrWhiteSpace(s)));
}

/// <summary>Кандидат в основне місце роботи: id трудових відносин, тип зайнятості з 1С і дата початку.</summary>
public sealed record PlacementCandidate(Guid EmploymentId, string? EmploymentType, DateOnly StartDate);

/// <summary>
/// Вибір основного місця роботи серед активних відносин особи (ADR-0023): спершу <c>EmploymentType = main</c>, далі найпізніший початок, далі менший id
/// (порядок <c>uuid</c> PostgreSQL — побайтовий). Без типу — правило <c>GetPlacements</c> (найпізніший початок, менший id).
/// </summary>
public static class MainPlacementRules
{
    public static PlacementCandidate? Pick(IEnumerable<PlacementCandidate> active) =>
        active.OrderByDescending(c => c.EmploymentType == Contracts.EmploymentTypes.Main)
            .ThenByDescending(c => c.StartDate)
            .ThenBy(c => c.EmploymentId.ToString("N"), StringComparer.Ordinal)
            .FirstOrDefault();
}

public sealed class Employment : ExternalEntity
{
    public Guid PersonId { get; private set; }
    public Guid StaffingUnitId { get; private set; }
    public decimal Fte { get; private set; }
    public DateOnly StartDate { get; private set; }
    public DateOnly? EndDate { get; private set; }
    [Sensitive] public decimal? Salary { get; private set; }
    public Guid? ManagerPersonId { get; private set; }

    /// <summary>Кінець випробувального терміну (з імпорту оргструктури; справа Onboarding має пріоритет у кабінеті).</summary>
    public DateOnly? ProbationEndDate { get; private set; }

    /// <summary>Кінець строкового договору; null — безстроковий або невідомо.</summary>
    public DateOnly? ContractEndDate { get; private set; }

    /// <summary>Тип зайнятості з 1С (<see cref="Contracts.EmploymentTypes"/>); null — невідомо.</summary>
    public string? EmploymentType { get; private set; }

    /// <summary>Нормалізований код підстави звільнення з 1С (напр. <c>kzpp-38</c>); лише разом з <see cref="EndDate"/>.</summary>
    public string? ExitBasis { get; private set; }

    private Employment() { }

    public Employment(string source, string extRef, Guid personId, Guid staffingUnitId, decimal fte,
        DateOnly startDate, DateOnly? endDate, decimal? salary)
    {
        Source = source;
        ExtRef = extRef;
        Update(personId, staffingUnitId, fte, startDate, endDate, salary);
    }

    public void Update(Guid personId, Guid staffingUnitId, decimal fte, DateOnly startDate, DateOnly? endDate, decimal? salary)
    {
        PersonId = personId;
        StaffingUnitId = staffingUnitId;
        Fte = fte;
        StartDate = startDate;
        EndDate = endDate;
        Salary = salary;
    }

    public void SetManager(Guid? managerPersonId) => ManagerPersonId = managerPersonId;

    /// <summary>Виміри HR-метрик: тип зайнятості й підстава звільнення (без кінця відносин підстава не зберігається).</summary>
    public void SetMetricDimensions(string? employmentType, string? exitBasis)
    {
        EmploymentType = employmentType;
        ExitBasis = EndDate is null ? null : exitBasis;
    }

    public void SetDeadlines(DateOnly? probationEnd, DateOnly? contractEnd)
    {
        ProbationEndDate = probationEnd;
        ContractEndDate = contractEnd;
    }
}
