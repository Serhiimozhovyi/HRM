using Hrm.Platform.Domain;

namespace Hrm.Modules.Org.Domain;

/// <summary>Види строкових умов трудових відносин (аркуш <c>employment_terms</c> імпорту оргструктури).</summary>
public static class EmploymentTermKinds
{
    public const string TemporaryAllowance = "temporary_allowance";
    public const string Combination = "combination";
    public const string Acting = "acting";
    public const string TemporaryTransfer = "temporary_transfer";

    public static readonly IReadOnlyList<string> All = [TemporaryAllowance, Combination, Acting, TemporaryTransfer];
}

/// <summary>
/// Строкова умова трудових відносин (тимчасова доплата, суміщення, виконання обов'язків, тимчасове переведення): лише вид і дати.
/// Суми, відсотки й підстави не зберігаються (це оплата, Q-55): колонки з ними імпорт ігнорує.
/// </summary>
public sealed class EmploymentTerm : ExternalEntity
{
    public Guid EmploymentId { get; private set; }
    public Guid PersonId { get; private set; }
    public string Kind { get; private set; } = "";
    public DateOnly? StartDate { get; private set; }
    public DateOnly EndDate { get; private set; }
    public Guid ImportId { get; private set; }

    private EmploymentTerm() { }

    public EmploymentTerm(string source, string extRef, Guid employmentId, Guid personId, string kind, DateOnly? start, DateOnly end, Guid importId)
    {
        Source = source;
        ExtRef = extRef;
        Set(employmentId, personId, kind, start, end, importId);
    }

    public bool Differs(Guid employmentId, string kind, DateOnly? start, DateOnly end) =>
        EmploymentId != employmentId || Kind != kind || StartDate != start || EndDate != end;

    public void Update(Guid employmentId, Guid personId, string kind, DateOnly? start, DateOnly end, Guid importId) =>
        Set(employmentId, personId, kind, start, end, importId);

    private void Set(Guid employmentId, Guid personId, string kind, DateOnly? start, DateOnly end, Guid importId)
    {
        EmploymentId = employmentId;
        PersonId = personId;
        Kind = kind;
        StartDate = start;
        EndDate = end;
        ImportId = importId;
    }
}

/// <summary>Коди причин відхилення рядка імпорту (без значень полів).</summary>
public static class RejectionCodes
{
    public const string MissingHireDate = "missing_hire_date";
    public const string BadFte = "bad_fte";
    public const string UnitNotFound = "unit_not_found";
    public const string BadDate = "bad_date";
    public const string MissingName = "missing_name";
    public const string ManagerNotFound = "manager_not_found";
    public const string Other = "other";
}

/// <summary>
/// Відхилений рядок останнього імпорту джерела: лише місце (аркуш, рядок, ext_ref) і код причини, без значень полів. Кожен імпорт
/// джерела замінює всі його рядки. З нього нічна перевірка даних ставить задачу «відхилений рядок».
/// </summary>
public sealed class ImportRejection : Entity
{
    public string Source { get; private set; } = "";
    public string Dataset { get; private set; } = "structure";
    public Guid ImportId { get; private set; }
    public string Sheet { get; private set; } = "";
    public int Row { get; private set; }
    public string ExtRef { get; private set; } = "";
    public string? StaffingUnitExtRef { get; private set; }
    public string Code { get; private set; } = "";

    private ImportRejection() { }

    public ImportRejection(string source, Guid importId, string sheet, int row, string extRef, string? staffingUnitExtRef, string code)
    {
        Source = source;
        ImportId = importId;
        Sheet = sheet;
        Row = row;
        ExtRef = extRef.Length > 100 ? extRef[..100] : extRef;
        StaffingUnitExtRef = staffingUnitExtRef is { Length: > 100 } s ? s[..100] : staffingUnitExtRef;
        Code = code;
    }
}
