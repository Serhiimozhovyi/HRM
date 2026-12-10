namespace Hrm.Modules.ManagerCabinet.Application;

// DTO кабінету керівника: жодних окладів, ФОП, РНОКПП, email, військового обліку й психологічних даних (рефлексійний тест).

/// <summary>Давність оргструктури області (найстаріший з останніх імпортів за її джерелами); назви джерела немає навмисно.</summary>
public sealed record FreshnessDto(DateTimeOffset? ImportedAt);

public sealed record RootDepartmentDto(Guid Id, string Name);

/// <summary>Розділи, доступні користувачеві (дозвіл джерела й тогл модуля): UI не показує розділ, який тут <c>false</c>.</summary>
public sealed record SectionFlagsDto(bool Vacancies, bool Newcomers, bool Team, bool Turnover);

public sealed record ScopeDto(
    IReadOnlyList<RootDepartmentDto> Roots, Guid? DefaultDepartmentId, FreshnessDto DataFreshness, SectionFlagsDto Sections,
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

/// <summary>Плитки головної. Секція без права-джерела (чи з вимкненим тоглом) — <c>null</c>.</summary>
public sealed record SummaryDto(
    DateOnly AsOf, Guid? DepartmentId, FreshnessDto DataFreshness, bool ScopeConfigured, string? EmptyStateMessage,
    StaffingTileDto? Staffing, TenureTileDto? Tenure, VacancyTileDto? Vacancies, NewcomerTileDto? Newcomers, TurnoverTileDto? Turnover);

public sealed record PositionStaffingDto(Guid PositionId, string PositionName, decimal PlannedRate, decimal FilledFte, decimal Deviation, decimal? FillPercent, int People);

/// <summary>Підрозділ у таблиці укомплектованості: власні ставки й сума з підпорядкованими (в межах області).</summary>
public sealed record DepartmentStaffingDto(
    Guid DepartmentId, Guid? ParentId, string Name, decimal PlannedRate, decimal FilledFte, decimal Deviation, decimal? FillPercent,
    decimal SubtreePlannedRate, decimal SubtreeFilledFte, decimal? SubtreeFillPercent, bool BelowThreshold,
    IReadOnlyList<PositionStaffingDto> Positions);

public sealed record StaffingDto(DateOnly AsOf, decimal ThresholdPercent, IReadOnlyList<DepartmentStaffingDto> Departments);

public sealed record TeamDepartmentDto(Guid Id, Guid? ParentId, string Name, string? HeadName);

public sealed record ManagerTeamMemberDto(
    Guid PersonId, string FullName, Guid DepartmentId, string DepartmentName, string PositionName, DateOnly StartDate, decimal? TenureYears,
    bool OnAdaptation);

public sealed record VacantSlotDto(Guid DepartmentId, string DepartmentName, Guid PositionId, string PositionName, decimal VacantRate);

public sealed record TeamDto(
    IReadOnlyList<TeamDepartmentDto> Departments, IReadOnlyList<ManagerTeamMemberDto> People, string? NextCursor, IReadOnlyList<VacantSlotDto> VacantSlots);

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
    string Key, string Module, string Kind, string Title, string Subject, string? DepartmentName, DateOnly? DueOn, bool Overdue, string Link);

public sealed record InboxModuleDto(string Module, int Count);

/// <summary>
/// <see cref="Total"/> — справжня кількість усіх дій користувача (для лічильника в меню), незалежно від фільтра модуля й ліміту списку;
/// <see cref="Truncated"/> — у <see cref="Items"/> показано не всі дії (ліміт на джерело).
/// </summary>
public sealed record InboxDto(int Total, int OverdueTotal, bool Truncated, IReadOnlyList<InboxModuleDto> Modules, IReadOnlyList<InboxItemDto> Items);
