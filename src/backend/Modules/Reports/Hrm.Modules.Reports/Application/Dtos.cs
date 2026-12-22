namespace Hrm.Modules.Reports.Application;

/// <summary>Значення складової: прихована клітинка — <c>{ value: null, suppressed: true }</c>; немає даних — <c>{ value: null, suppressed: false }</c>.</summary>
public sealed record SuppressedValueDto(decimal? Value, bool Suppressed)
{
    public static readonly SuppressedValueDto Hidden = new(null, true);
    public static readonly SuppressedValueDto None = new(null, false);
}

/// <summary>Опис метрики каталогу: складові, розрізи, фільтри, періоди; <c>available</c> — у користувача є дозвіл (і тогл для військових).</summary>
public sealed record HrMetricDefinitionDto(
    string Code, string Title, string Formula, IReadOnlyList<string> Components, IReadOnlyList<string> Cuts, IReadOnlyList<string> Filters,
    IReadOnlyList<string> Periods, bool Sensitive, bool Available);

public sealed record HrMetricCatalogDto(IReadOnlyList<HrMetricDefinitionDto> Metrics, int MinGroup, int EarlyLeaveDays, IReadOnlyList<int> SensitiveDepths,
    int EarlyLeaveDaysLong, int StaffingMinPct, int MilitaryQuotaPct);

/// <summary>Давність джерел останнього знімка: імпорт Org, імпорт відсутностей, кількість пізньої прив'язки відносин.</summary>
public sealed record HrMetricSourcesDto(DateTimeOffset? OrgImportedAt, DateTimeOffset? AbsencesImportedAt, int LateMapped);

/// <summary>Клітинка розрізу: ключ (id чи код), назва й складові метрики.</summary>
public sealed record HrMetricCellDto(string Key, string Label, IReadOnlyDictionary<string, SuppressedValueDto> Values);

/// <summary>Підсумок «разом» (у межах фільтрів і області).</summary>
public sealed record HrMetricTotalDto(IReadOnlyDictionary<string, SuppressedValueDto> Values);

/// <summary>
/// Значення однієї метрики. <c>monthStatus</c>: <c>open</c> (уточнюється до дня закриття), <c>closed</c>, <c>missing</c> (знімка ще немає).
/// <c>approximate</c> — позначки наближеної історії місяців періоду (<c>structure</c>, <c>military_no_history</c>).
/// </summary>
public sealed record HrMetricValuesResult(
    string Metric, string Period, string Anchor, string Cut, string MonthStatus, DateTimeOffset? BuiltAt, IReadOnlyList<string> Approximate,
    IReadOnlyList<HrMetricCellDto> Cells, HrMetricTotalDto Total)
{
    /// <summary>Назви кодів причин у <c>exit_reasons</c>; для решти метрик — порожньо.</summary>
    public IReadOnlyDictionary<string, string> ComponentLabels { get; init; } = new Dictionary<string, string>();
}

public sealed record HrMetricSeriesPointDto(string Month, string MonthStatus, IReadOnlyList<string> Approximate, IReadOnlyDictionary<string, SuppressedValueDto> Values);

public sealed record HrMetricSeriesResult(string Metric, IReadOnlyList<HrMetricSeriesPointDto> Points);

/// <summary>
/// Плитки огляду. Секція без дозволу (чи тогла) — null: <c>workforce</c> (<c>reports.metrics.read</c>: чисельність, FTE, середня чисельність,
/// укомплектованість, вакансії, загальна плинність), <c>exits</c> (<c>reports.metrics.exits</c>: види плинності, рання плинність, частка відомих причин),
/// <c>absence</c> (<c>reports.metrics.absence</c>), <c>military</c> (<c>reports.metrics.military</c>, тогл <c>reports.military</c>, область «все» чи підприємство).
/// </summary>
public sealed record HrMetricSummaryDto(
    string Period, string Anchor, string MonthStatus, DateTimeOffset? BuiltAt, IReadOnlyList<string> Approximate, HrMetricSourcesDto? Sources,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, SuppressedValueDto>>? Workforce,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, SuppressedValueDto>>? Exits,
    IReadOnlyDictionary<string, SuppressedValueDto>? Absence,
    IReadOnlyDictionary<string, SuppressedValueDto>? Military)
{
    /// <summary>Ставки у тривалій відсутності (<c>reports.metrics.absence</c>); без дозволу — null.</summary>
    public IReadOnlyDictionary<string, SuppressedValueDto>? AbsentRates { get; init; }

    /// <summary>Понаднормові з табеля (<c>reports.metrics.absence</c>, тогл <c>org.overtime</c>); інакше — null.</summary>
    public IReadOnlyDictionary<string, SuppressedValueDto>? Overtime { get; init; }
}

/// <summary>Значення виміру для фільтрів: підрозділ (з батьком і глибиною), підприємство, посада чи код виміру.</summary>
public sealed record HrMetricDimensionValueDto(string Kind, string Key, string Label, string? ParentKey, int? Depth);

public sealed record HrSnapshotRunDto(
    Guid Id, string Month, string Status, string Trigger, IReadOnlyList<string> Approximate, int LateMapped, bool MilitaryCounted,
    DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, Guid? ByUserId, string? Reason, string? ErrorCode);

public sealed record HrSnapshotRunPage(IReadOnlyList<HrSnapshotRunDto> Items, string? NextCursor);

/// <summary>Ручна перебудова місяця; причина обов'язкова для закритого місяця (до 1000 символів, без персональних даних).</summary>
public sealed record HrSnapshotRebuildRequest(string? Reason);

public sealed record HrSnapshotRebuildAccepted(Guid RunId, string Month);

/// <summary>Суб'єкт алерту: підрозділ чи підприємство (назви — з довідника знімка місяця алерту).</summary>
public sealed record HrMetricAlertSubjectDto(string Kind, Guid Id, string Label, Guid EnterpriseId, string EnterpriseLabel);

/// <summary>
/// Алерт HR-метрики. <c>value</c> і <c>threshold</c> — відсотки (один знак) або кількість окладів нижче мінімуму (<c>below-salary-range</c>, поріг 0);
/// <c>function</c> — код критичної функції (<c>staffing-critical</c>). <c>canAcknowledge</c> — відкритий і є дозвіл «узято до відома». Без ПІБ і сум.
/// </summary>
public sealed record HrMetricAlertDto(
    Guid Id, string Code, string Title, HrMetricAlertSubjectDto Subject, string? Function, string Month, decimal Value, decimal Threshold, string Status,
    string? ClosedReason, DateOnly FirstSeenOn, DateOnly LastSeenOn, DateTimeOffset? AcknowledgedAt, DateTimeOffset? ClosedAt, bool CanAcknowledge, string Link,
    uint Version);

public sealed record HrMetricAlertPage(IReadOnlyList<HrMetricAlertDto> Items, string? NextCursor);

/// <summary>«Узято до відома»: <c>version</c> — з картки (необов'язково; інша — 409 <c>hr_alert_version_conflict</c>).</summary>
public sealed record HrMetricAlertAcknowledgeRequest(uint? Version);
