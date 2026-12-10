using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;

namespace Hrm.Modules.Org.Domain;

/// <summary>
/// Відсутність працівника (копія документа 1С): прив'язана до трудових відносин, <c>person_id</c> денормалізовано для підрахунку за
/// особами. Зберігається лише вид із п'яти й дати; причини, діагнозу, коду виду 1С і номера листка непрацездатності немає. Зміни
/// рядків не потрапляють у <c>audit.change_log</c> (пакетна заміна; підсумок пише імпорт).
/// </summary>
public sealed class Absence : ExternalEntity
{
    public Guid EmploymentId { get; private set; }
    public Guid PersonId { get; private set; }
    public string Kind { get; private set; } = AbsenceKinds.Other;

    /// <summary>true — запис графіка відпусток (план); false — підтверджений документ (наказ, листок).</summary>
    public bool Planned { get; private set; }

    public DateOnly StartDate { get; private set; }

    /// <summary>Останній день відсутності, включно.</summary>
    public DateOnly EndDate { get; private set; }

    public Guid ImportId { get; private set; }

    private Absence() { }

    public Absence(string source, string extRef, Guid employmentId, Guid personId, string kind, bool planned, DateOnly start, DateOnly end, Guid importId)
    {
        Source = source;
        ExtRef = extRef;
        Set(employmentId, personId, kind, planned, start, end, importId);
    }

    public bool Differs(Guid employmentId, string kind, bool planned, DateOnly start, DateOnly end) =>
        EmploymentId != employmentId || Kind != kind || Planned != planned || StartDate != start || EndDate != end;

    public void Update(Guid employmentId, Guid personId, string kind, bool planned, DateOnly start, DateOnly end, Guid importId) =>
        Set(employmentId, personId, kind, planned, start, end, importId);

    private void Set(Guid employmentId, Guid personId, string kind, bool planned, DateOnly start, DateOnly end, Guid importId)
    {
        EmploymentId = employmentId;
        PersonId = personId;
        Kind = kind;
        Planned = planned;
        StartDate = start;
        EndDate = end;
        ImportId = importId;
    }
}

/// <summary>Знімок залишку щорічної відпустки трудових відносин; ключ — трудові відносини (<c>employment_id</c>). Кожне завантаження замінює всі залишки джерела.</summary>
public sealed class VacationBalance : Entity
{
    public string Source { get; private set; } = "";
    public DateOnly AsOf { get; private set; }
    public decimal AnnualDaysLeft { get; private set; }
    public Guid ImportId { get; private set; }

    /// <summary>Трудові відносини (первинний ключ; той самий <see cref="Entity.Id"/>).</summary>
    public Guid EmploymentId => Id;

    private VacationBalance() { }

    public VacationBalance(Guid employmentId, string source, DateOnly asOf, decimal annualDaysLeft, Guid importId)
    {
        Id = employmentId;
        Source = source;
        Update(asOf, annualDaysLeft, importId);
    }

    public void Update(DateOnly asOf, decimal annualDaysLeft, Guid importId)
    {
        AsOf = asOf;
        AnnualDaysLeft = annualDaysLeft;
        ImportId = importId;
    }
}
