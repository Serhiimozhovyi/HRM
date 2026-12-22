using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Domain;

namespace Hrm.Modules.Recruiting.Domain;

public enum RequisitionStatus { Draft, Submitted, Approved, Rejected }

public sealed class Requisition : Entity
{
    public RequisitionStatus Status { get; private set; }
    public Guid StaffingUnitId { get; private set; }
    public Guid DepartmentId { get; private set; }

    public string PositionName { get; private set; } = "";
    public string DepartmentName { get; private set; } = "";
    [Sensitive] public decimal? Salary { get; private set; }
    public Guid? ManagerPersonId { get; private set; }
    [Sensitive] public string? ManagerName { get; private set; }

    public int Headcount { get; private set; }
    public string FieldsJson { get; private set; } = "{}";

    /// <summary>Номер чинної версії змісту (БВ-2): 1 — створення, далі кожна збережена зміна чернетки.</summary>
    public int Version { get; private set; } = 1;

    /// <summary>Хто останнім змінив зміст: він, як і автор, не погоджує заявку.</summary>
    public Guid? EditedBy { get; private set; }

    /// <summary>Заявку повернуто на доопрацювання: статус знову чернетка, коментар — у <see cref="DecisionComment"/>. Скидається поданням.</summary>
    public DateTimeOffset? ReturnedAt { get; private set; }

    /// <summary>Скільки разів заявку подавали: ключ повторного сповіщення рекрутерів.</summary>
    public int SubmitCount { get; private set; }
    public DateTimeOffset? SubmittedAt { get; private set; }
    public DateTimeOffset? DecidedAt { get; private set; }
    public Guid? DecidedBy { get; private set; }
    public string? DecisionComment { get; private set; }

    /// <summary>
    /// Вилка окладу для оголошення (Q-282): публічна, на відміну від <see cref="Salary"/>. Заповнює C&amp;B або керівник найму
    /// (власник <c>org.salary.read</c> на підрозділ заявки), бачать усі читачі заявки й вакансії, потрапляє в текст публікації.
    /// </summary>
    public decimal? AdvertSalaryMin { get; private set; }
    public decimal? AdvertSalaryMax { get; private set; }
    public string? AdvertSalaryNote { get; private set; }

    private Requisition() { }

    /// <summary>Знімок посади, окладу, підрозділу й керівника береться зі штатної одиниці на момент створення.</summary>
    public static Requisition Create(StaffingUnitInfo unit, int headcount, string fieldsJson) => new()
    {
        Status = RequisitionStatus.Draft,
        StaffingUnitId = unit.Id,
        DepartmentId = unit.DepartmentId,
        PositionName = unit.PositionName,
        DepartmentName = unit.DepartmentName,
        Salary = unit.Salary,
        ManagerPersonId = unit.ManagerPersonId,
        ManagerName = unit.ManagerName,
        Headcount = headcount,
        FieldsJson = fieldsJson
    };

    public void Submit(Guid? by, DateTimeOffset now)
    {
        EnsureStatus(RequisitionStatus.Draft, "Подати можна лише чернетку.");
        Status = RequisitionStatus.Submitted;
        SubmittedAt = now;
        SubmitCount++;
        ReturnedAt = null;
        DecidedAt = null;
        DecidedBy = null;
        DecisionComment = null;
        Raise(new RequisitionSubmitted(Id, DepartmentId, DepartmentName, PositionName, by, SubmitCount));
    }

    /// <summary>Нова версія змісту чернетки (БВ-2). <paramref name="expectedVersion"/> — версія, яку бачив користувач.</summary>
    public RequisitionVersion Edit(int expectedVersion, int headcount, string fieldsJson, Guid? by)
    {
        EnsureStatus(RequisitionStatus.Draft, "Змінити можна лише чернетку або повернуту заявку.");
        if (expectedVersion != Version)
            throw new AppException("requisition_version_conflict", "Заявку вже змінив хтось інший. Оновіть сторінку й повторіть зміни.", 409);
        Headcount = headcount;
        FieldsJson = fieldsJson;
        EditedBy = by;
        Version++;
        return Snapshot();
    }

    public RequisitionVersion Snapshot() => new(Id, Version, Headcount, FieldsJson);

    /// <summary>Повернення на доопрацювання: заявка знову чернетка, автор бачить коментар і подає повторно.</summary>
    public void Return(Guid? by, DateTimeOffset now, string comment)
    {
        EnsureStatus(RequisitionStatus.Submitted, "Повернути можна лише подану заявку.");
        EnsureNotAuthor(by);
        Decide(RequisitionStatus.Draft, by, now, comment);
        ReturnedAt = now;
        Raise(new RequisitionDecided(Id, DepartmentId, PositionName, CreatedBy, RequisitionOutcomes.Returned, SubmitCount));
    }

    public Vacancy Approve(Guid? by, DateTimeOffset now, string? comment)
    {
        EnsureStatus(RequisitionStatus.Submitted, "Погодити можна лише подану заявку.");
        EnsureNotAuthor(by);
        Decide(RequisitionStatus.Approved, by, now, comment);
        var vacancy = new Vacancy(this, now);
        Raise(new RequisitionApproved(Id, vacancy.Id, DepartmentId, PositionName));
        Raise(new RequisitionDecided(Id, DepartmentId, PositionName, CreatedBy, RequisitionOutcomes.Approved, SubmitCount));
        return vacancy;
    }

    public void Reject(Guid? by, DateTimeOffset now, string comment)
    {
        EnsureStatus(RequisitionStatus.Submitted, "Відхилити можна лише подану заявку.");
        EnsureNotAuthor(by);
        Decide(RequisitionStatus.Rejected, by, now, comment);
        Raise(new RequisitionDecided(Id, DepartmentId, PositionName, CreatedBy, RequisitionOutcomes.Rejected, SubmitCount));
    }

    public void SetAdvertSalary(decimal? min, decimal? max, string? note)
    {
        if (Status == RequisitionStatus.Rejected)
            throw new AppException("requisition_invalid_status", "Відхиленій заявці вилку для оголошення не змінюють.", 409);
        AdvertSalaryMin = min;
        AdvertSalaryMax = max;
        AdvertSalaryNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
    }

    private void Decide(RequisitionStatus status, Guid? by, DateTimeOffset now, string? comment)
    {
        Status = status;
        DecidedAt = now;
        DecidedBy = by;
        DecisionComment = comment;
    }

    private void EnsureNotAuthor(Guid? by)
    {
        if (by is not null && (CreatedBy == by || EditedBy == by))
            throw new AppException("self_approval", "Не можна погоджувати або відхиляти власну заявку.", 409);
    }

    private void EnsureStatus(RequisitionStatus expected, string message)
    {
        if (Status != expected) throw new AppException("requisition_invalid_status", message, 409);
    }
}

/// <summary>Знімок змісту заявки (БВ-2): незмінний, номер — у межах заявки. Хто й коли — <c>CreatedBy</c>/<c>CreatedAt</c>.</summary>
public sealed class RequisitionVersion : Entity
{
    public Guid RequisitionId { get; private set; }
    public int Number { get; private set; }
    public int Headcount { get; private set; }
    public string FieldsJson { get; private set; } = "{}";

    private RequisitionVersion() { }

    internal RequisitionVersion(Guid requisitionId, int number, int headcount, string fieldsJson)
    {
        RequisitionId = requisitionId;
        Number = number;
        Headcount = headcount;
        FieldsJson = fieldsJson;
    }
}

/// <summary>Шаблон заявки (БВ-2): готовий зміст полів, зокрема додаткових; без окладу й персональних даних.</summary>
public sealed class RequisitionTemplate : Entity
{
    public string Name { get; private set; } = "";
    public string FieldsJson { get; private set; } = "{}";
    public bool IsActive { get; private set; } = true;

    private RequisitionTemplate() { }

    public RequisitionTemplate(string name, string fieldsJson) => Update(name, fieldsJson, true);

    public void Update(string name, string fieldsJson, bool isActive)
    {
        Name = name.Trim();
        FieldsJson = fieldsJson;
        IsActive = isActive;
    }
}

public sealed class Vacancy : Entity
{
    public Guid RequisitionId { get; private set; }
    public Guid DepartmentId { get; private set; }
    public string Title { get; private set; } = "";
    public string DepartmentName { get; private set; } = "";
    [Sensitive] public decimal? Salary { get; private set; }
    public int Openings { get; private set; }

    /// <summary>Скільки місць уже заповнено; змінюється разом із наймом в одній транзакції (xmin серіалізує паралельні найми).</summary>
    public int HiredCount { get; private set; }
    public string Status { get; private set; } = VacancyStatus.Open;
    public DateTimeOffset OpenedAt { get; private set; }
    public DateTimeOffset? ClosedAt { get; private set; }

    /// <summary>Найвищий поріг «вакансія відкрита N днів», про який уже повідомили.</summary>
    public int AgeNotifiedDays { get; private set; }

    /// <summary>Етап «Прийнятий» лише з прийнятим офером (Q-303); для вакансій з усним офером HR вимикає.</summary>
    public bool OfferRequired { get; private set; } = true;

    private Vacancy() { }

    internal Vacancy(Requisition requisition, DateTimeOffset now)
    {
        RequisitionId = requisition.Id;
        DepartmentId = requisition.DepartmentId;
        Title = requisition.PositionName;
        DepartmentName = requisition.DepartmentName;
        Salary = requisition.Salary;
        Openings = requisition.Headcount;
        OpenedAt = now;
    }

    public void SetOfferRequired(bool required) => OfferRequired = required;

    public bool IsOpen => Status == VacancyStatus.Open;

    /// <summary>Закривається, коли кількість найнятих досягла кількості ставок.</summary>
    public void Close(DateTimeOffset now)
    {
        Status = VacancyStatus.Closed;
        ClosedAt = now;
    }

    /// <summary>
    /// Реєструє найм: збільшує лічильник (рядок вакансії завжди оновлюється, тому паралельний найм отримає конфлікт xmin)
    /// і закриває вакансію, коли місця закінчилися. Повертає true, якщо вакансію щойно закрито.
    /// </summary>
    public bool RegisterHire(DateTimeOffset now)
    {
        if (!IsOpen) throw new AppException("vacancy_closed", "Вакансію закрито: усі місця заповнено.", 409);
        if (HiredCount >= Openings) throw new AppException("vacancy_filled", "Усі місця за вакансією вже заповнено.", 409);
        HiredCount++;
        if (HiredCount < Openings) return false;
        Close(now);
        return true;
    }

    public void MarkAgeNotified(int days)
    {
        if (days <= AgeNotifiedDays) return;
        AgeNotifiedDays = days;
        Raise(new VacancyAgeThresholdReached(Id, DepartmentId, Title, DepartmentName, days));
    }
}

public static class VacancyStatus
{
    public const string Open = "open";
    public const string Closed = "closed";
}
