namespace Hrm.Modules.ManagerCabinet.Application;

// DTO кабінету керівника: жодних окладів, ФОП, РНОКПП, email, військового обліку й психологічних даних (рефлексійний тест).

/// <summary>Давність оргструктури області (найстаріший з останніх імпортів за її джерелами); назви джерела немає навмисно.</summary>
public sealed record FreshnessDto(DateTimeOffset? ImportedAt);

/// <summary>
/// Давність відсутностей з імпорту: <see cref="HasAnyImport"/> = false — імпорту не було (порожній стан, не нулі); <see cref="Stale"/> — дані
/// старші за <c>manager-cabinet.absence-stale-hours</c> (48 год) або давність невідома. Область може мати кілька джерел (баз 1С):
/// <see cref="Partial"/> = true — імпорт є лише для <see cref="CoveredDepartments"/> з <see cref="TotalDepartments"/> підрозділів, цифри
/// відсутностей неповні («дані не для всіх підрозділів»); <see cref="ImportedAt"/> — найстаріший імпорт покритих джерел.
/// </summary>
public sealed record AbsenceFreshnessDto(
    DateTimeOffset? ImportedAt, bool HasAnyImport, bool Stale, bool Partial = false, int CoveredDepartments = 0, int TotalDepartments = 0);

/// <summary>
/// Давність за наборами даних: оргструктура й відсутності (різний ритм оновлення). Така сама форма в <c>/scope</c>, <c>/summary</c> і
/// <c>/deadlines</c>; <see cref="Absences"/> = null без <c>manager.absence.read</c> (чи з вимкненим тоглом секцій).
/// </summary>
public sealed record DataFreshnessDto(FreshnessDto Structure, AbsenceFreshnessDto? Absences);

public sealed record RootDepartmentDto(Guid Id, string Name);

/// <summary>Розділи, доступні користувачеві (дозвіл джерела й тогл модуля): UI не показує розділ, який тут <c>false</c>.</summary>
public sealed record SectionFlagsDto(bool Vacancies, bool Newcomers, bool Team, bool Turnover, bool Absences = false, bool Risks = false, bool People = false);

public sealed record ScopeDto(
    IReadOnlyList<RootDepartmentDto> Roots, Guid? DefaultDepartmentId, DataFreshnessDto DataFreshness, SectionFlagsDto Sections,
    bool ScopeConfigured, string? EmptyStateMessage);

public sealed record StaffingTileDto(decimal PlannedRate, decimal FilledFte, decimal Deviation, decimal? FillPercent, int People);

public sealed record TenureTileDto(decimal? CompanyYears, decimal? PositionYears);

public sealed record AgeBucketDto(int Days, int Count);

public sealed record VacancyTileDto(
    int Open, decimal RatesToClose, decimal? UncoveredVacantRates, decimal? AverageAgeDays, IReadOnlyList<AgeBucketDto> OlderThan,
    int ClosedInPeriod, decimal? AverageClosingDays, int ClosingMonths);

public sealed record NewcomerTileDto(int Count, int Overdue);

public sealed record TurnoverTileDto(
    decimal? TurnoverPercent, int Left, decimal AverageHeadcount, decimal? EarlyTurnoverPercent, int EarlyCohort, int EarlyLeft, int Months,
    int EarlyLeaveDays);

public sealed record PresenceKindsDto(int Annual, int Unpaid, int Sick, int Maternity, int Other);

/// <summary>Люди із залишком щорічної відпустки не менше <see cref="WarnDays"/>; <see cref="People"/> = null, якщо залишків не завантажено.</summary>
public sealed record BalanceWarnDto(int? People, DateOnly? AsOf, int WarnDays);

/// <summary>«Стан працівників» на день: фактично працюють і відсутні за видами (лише підтверджені відсутності).</summary>
public sealed record PresenceTileDto(
    DateOnly AsOf, int Headcount, int Working, int Absent, PresenceKindsDto ByKind, BalanceWarnDto BalanceWarn, AbsenceFreshnessDto Freshness,
    bool Partial = false, int CoveredDepartments = 0, int TotalDepartments = 0);

/// <summary>
/// Плитки головної. Секція без права-джерела (чи з вимкненим тоглом) — <c>null</c>; <see cref="Presence"/> — також без жодного імпорту
/// відсутностей (порожній стан замість нулів). <see cref="DataFreshness"/> — як у <c>/scope</c>: <c>{ structure, absences }</c>.
/// </summary>
public sealed record SummaryDto(
    DateOnly AsOf, Guid? DepartmentId, DataFreshnessDto DataFreshness, bool ScopeConfigured, string? EmptyStateMessage,
    StaffingTileDto? Staffing, TenureTileDto? Tenure, VacancyTileDto? Vacancies, NewcomerTileDto? Newcomers, TurnoverTileDto? Turnover,
    PresenceTileDto? Presence = null, LearningTileDto? Learning = null);

/// <summary>Плитка «Навчання команди»: лише кількості (працівників, у навчанні, пройдено за 12 місяців, прострочено, % завершення обов'язкових).</summary>
public sealed record LearningTileDto(int Employees, int Assigned, int InProgress, int Completed, int Overdue, int MandatoryCompletionPercent);

public sealed record PositionStaffingDto(Guid PositionId, string PositionName, decimal PlannedRate, decimal FilledFte, decimal Deviation, decimal? FillPercent, int People);

/// <summary>Підрозділ у таблиці укомплектованості: власні ставки й сума з підпорядкованими (в межах області).</summary>
public sealed record DepartmentStaffingDto(
    Guid DepartmentId, Guid? ParentId, string Name, decimal PlannedRate, decimal FilledFte, decimal Deviation, decimal? FillPercent,
    decimal SubtreePlannedRate, decimal SubtreeFilledFte, decimal? SubtreeFillPercent, bool BelowThreshold,
    IReadOnlyList<PositionStaffingDto> Positions);

public sealed record StaffingDto(DateOnly AsOf, decimal ThresholdPercent, IReadOnlyList<DepartmentStaffingDto> Departments);

public sealed record TeamDepartmentDto(Guid Id, Guid? ParentId, string Name, string? HeadName);

/// <summary>Позначка «зараз відсутній»: вид і останній день відсутності (включно). Лише з <c>manager.absence.read</c>.</summary>
public sealed record TeamAbsenceMarkDto(string Kind, DateOnly Until);

public sealed record ManagerTeamMemberDto(
    Guid PersonId, string FullName, Guid DepartmentId, string DepartmentName, string PositionName, DateOnly StartDate, decimal? TenureYears,
    bool OnAdaptation, TeamAbsenceMarkDto? Absence = null);

public sealed record VacantSlotDto(Guid DepartmentId, string DepartmentName, Guid PositionId, string PositionName, decimal VacantRate);

public sealed record TeamDto(
    IReadOnlyList<TeamDepartmentDto> Departments, IReadOnlyList<ManagerTeamMemberDto> People, string? NextCursor, IReadOnlyList<VacantSlotDto> VacantSlots);

/// <summary>Місце роботи особи в підрозділах області (чинне чи минуле), з копії 1С. Без окладу.</summary>
public sealed record PersonPlacementDto(string DepartmentName, string PositionName, DateOnly StartDate, DateOnly? EndDate);

/// <summary>Відсутності особи за [<see cref="From"/>, <see cref="To"/>] і залишок щорічної відпустки. Лише з <c>manager.absence.read</c>.</summary>
public sealed record PersonAbsencesDto(
    DateOnly From, DateOnly To, IReadOnlyList<AbsenceIntervalDto> Intervals, decimal? AnnualDaysLeft, DateOnly? BalanceAsOf, bool BalanceWarn);

/// <summary>
/// Картка працівника: те саме, що рядок «Команди», плюс шлях підрозділу, керівник, місця роботи в області, строки, відсутності (за дозволом) і
/// посилання на справи прийому й звільнення (за дозволами цих справ). Без контактів, окладу й військового обліку.
/// </summary>
public sealed record PersonCardDto(
    Guid PersonId, string FullName, Guid DepartmentId, IReadOnlyList<string> DepartmentPath, string PositionName, string? HeadName,
    DateOnly StartDate, DateOnly CompanyStartDate, decimal? TenureYears, decimal? PositionYears, TeamAbsenceMarkDto? Absence,
    IReadOnlyList<PersonPlacementDto> Placements, IReadOnlyList<DeadlineDto> Deadlines, PersonAbsencesDto? Absences,
    Guid? OnboardingCaseId, Guid? ExitCaseId, DataFreshnessDto DataFreshness);

public sealed record FunnelStageDto(string Code, string Name, int SortOrder, int Count);

public sealed record VacancyRowDto(
    Guid VacancyId, string Title, Guid DepartmentId, string DepartmentName, int Openings, int Hired, DateTimeOffset OpenedAt, int AgeDays,
    bool Mine, IReadOnlyList<FunnelStageDto> Stages, int Applications, int Finalists, int SlaOverdue);

public sealed record VacanciesDto(IReadOnlyList<int> AgeThresholds, IReadOnlyList<VacancyRowDto> Items);

public sealed record NewcomerRowDto(
    Guid CaseId, string NewcomerName, string PositionName, Guid DepartmentId, string DepartmentName, string Status, DateOnly? StartDate,
    DateOnly? ProbationEndDate, string? MentorName, int TasksDone, int TasksTotal, int TasksOverdue, int? NextCheckpointDay,
    DateOnly? NextCheckpointDue, int MissedCheckpoints, bool DecisionDue, bool Overdue);

public sealed record NewcomersDto(IReadOnlyList<NewcomerRowDto> Items);

public sealed record InboxItemDto(
    string Key, string Module, string Kind, string Title, string Subject, string? DepartmentName, DateOnly? DueOn, bool Overdue, string Link,
    string? PersonName = null);

public sealed record InboxModuleDto(string Module, int Count);

/// <summary>
/// <see cref="Total"/> — справжня кількість усіх дій користувача (для лічильника в меню), незалежно від фільтра модуля й ліміту списку;
/// <see cref="Truncated"/> — у <see cref="Items"/> показано не всі дії (ліміт на джерело).
/// </summary>
public sealed record InboxDto(int Total, int OverdueTotal, bool Truncated, IReadOnlyList<InboxModuleDto> Modules, IReadOnlyList<InboxItemDto> Items);

// ---- Відсутності, графік відпусток і найближчі строки (зріз 2) ----

public sealed record AbsenceIntervalDto(string Kind, DateOnly Start, DateOnly End, bool Planned);

public sealed record AbsenceRowDto(
    Guid PersonId, string FullName, Guid DepartmentId, string DepartmentName, string PositionName, IReadOnlyList<AbsenceIntervalDto> Intervals,
    decimal? AnnualDaysLeft, bool BalanceWarn);

/// <summary>Конфлікт графіка: у групі (підрозділ, посада) одночасно відсутні <see cref="PeakAbsent"/> з <see cref="GroupSize"/>.</summary>
public sealed record AbsenceConflictDto(
    Guid DepartmentId, string DepartmentName, string PositionName, DateOnly From, DateOnly To, int PeakAbsent, int GroupSize);

/// <summary>
/// Календар відсутностей. <see cref="HasData"/> = false — відсутностей ще не імпортовано (<see cref="EmptyStateMessage"/> замість порожніх
/// рядків). <see cref="BalanceAsOf"/> — дата, на яку порахований залишок відпустки.
/// </summary>
public sealed record AbsencesDto(
    DateOnly From, DateOnly To, bool HasData, string? EmptyStateMessage, AbsenceFreshnessDto Freshness, IReadOnlyList<AbsenceRowDto> Rows,
    int PeopleTotal, bool Truncated, DateOnly? BalanceAsOf, int BalanceWarnDays, IReadOnlyList<AbsenceConflictDto> Conflicts);

/// <summary><see cref="Kind"/>: <c>probation_end</c>, <c>contract_end</c> чи <c>absence_return</c> (вихід з довгої відсутності, без виду й причини).</summary>
public sealed record DeadlineDto(string Kind, Guid? PersonId, string FullName, string DepartmentName, string PositionName, DateOnly Date);

public sealed record DeadlinesDto(
    DateOnly From, DateOnly To, int Days, bool Truncated, DataFreshnessDto DataFreshness, IReadOnlyList<DeadlineDto> Items);
