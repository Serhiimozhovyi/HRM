using Hrm.Platform.Messaging;

namespace Hrm.Modules.Reports.Contracts;

/// <summary>Маркер збірки для тестів меж модулів.</summary>
public static class AssemblyMarker;

public static class ReportsFeatureKeys
{
    /// <summary>Модуль Reports: ендпоінти <c>/api/v1/reports</c>, джоби <c>reports-*</c>.</summary>
    public const string Module = "reports";

    /// <summary>Знімки й API HR-метрик.</summary>
    public const string HrMetrics = "reports.hr-metrics";

    /// <summary>Військові лічильники за підприємствами (лише разом з <c>hr-military</c>).</summary>
    public const string Military = "reports.military";
}

public static class ReportsPermissionCodes
{
    /// <summary>Нечутливі метрики (чисельність, FTE, укомплектованість, вакансії, загальна плинність) в області підрозділу.</summary>
    public const string MetricsRead = "reports.metrics.read";

    /// <summary>Види плинності, причини звільнення й рання плинність.</summary>
    public const string MetricsExits = "reports.metrics.exits";

    /// <summary>Відсутності: загальний рівень і довгі відсутності.</summary>
    public const string MetricsAbsence = "reports.metrics.absence";

    /// <summary>Військові лічильники рівня підприємства (лише область «все» або «підприємство»).</summary>
    public const string MetricsMilitary = "reports.metrics.military";

    /// <summary>Журнал знімків і ручна перебудова місяця (лише область «все»).</summary>
    public const string SnapshotManage = "reports.snapshot.manage";
}

/// <summary>Знімки місяців перебудовано (перші числа місяців, записаних цим проходом). Слухає Reports (алерти, PR 2).</summary>
[IntegrationEvent("reports.snapshot-built")]
public sealed record HrSnapshotBuilt(IReadOnlyList<DateOnly> Months) : IIntegrationEvent;

/// <summary>Ручну перебудову місяця поставлено в чергу (рядок <c>snapshot_run</c> зі статусом <c>building</c>); обробляє сам Reports.</summary>
[IntegrationEvent("reports.snapshot-rebuild-requested")]
public sealed record HrSnapshotRebuildRequested(Guid RunId) : IIntegrationEvent;

/// <summary>Нічні джоби Reports (Worker). Тогли перевіряються на кожному тіку.</summary>
public interface IReportsJobs
{
    /// <summary>
    /// Нічний прохід <c>reports-snapshot</c>: відкриті місяці повністю, закриття, перерахунок датованих фактів закритих місяців, бекфіл. Повертає кількість
    /// записаних місяців; −1 — триває інша побудова (пропуск).
    /// </summary>
    Task<int> RunSnapshot(CancellationToken ct = default);

    /// <summary>Ретенція: місяці старші за <c>reports.snapshot-retention-months</c>, журнал побудов старший за 365 днів (крім останнього рядка місяця).</summary>
    Task<int> RunRetention(CancellationToken ct = default);
}
