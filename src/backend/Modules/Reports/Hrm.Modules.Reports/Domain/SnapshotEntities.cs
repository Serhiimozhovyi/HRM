using Hrm.Platform.Domain;

namespace Hrm.Modules.Reports.Domain;

public static class SnapshotStatuses
{
    public const string Building = "building";
    public const string Open = "open";
    public const string Closed = "closed";
    public const string Failed = "failed";
}

public static class SnapshotTriggers
{
    public const string Nightly = "nightly";
    public const string OrgImported = "org_imported";
    public const string Backfill = "backfill";
    public const string Manual = "manual";
}

/// <summary>Позначки наближеної історії місяця.</summary>
public static class ApproximateFlags
{
    /// <summary>Довідники (дерево, штатний розпис, атрибути) взято поточні, а не місяця.</summary>
    public const string Structure = "structure";

    /// <summary>Військових лічильників місяця немає (історії в HR Admin немає).</summary>
    public const string MilitaryNoHistory = "military_no_history";
}

/// <summary>
/// Запис про побудову знімка місяця. Аудитується (<c>audit.change_log</c>): ручна перебудова з виконавцем і причиною з'являється в журналі змін
/// автоматично. Останній успішний рядок місяця — стан місяця (<c>open</c>/<c>closed</c>, хеш фактів, позначки наближеності).
/// </summary>
public sealed class SnapshotRun : Entity
{
    public DateOnly Month { get; private set; }
    public string Status { get; private set; } = SnapshotStatuses.Building;
    public string[] Approximate { get; private set; } = [];
    public string? FactsHash { get; private set; }
    public int LateMapped { get; private set; }

    /// <summary>Військові лічильники місяця є (<c>military_month</c>); false — не рахувались (тогл, шлюз HR Admin чи бекфіл), API віддає null.</summary>
    public bool MilitaryCounted { get; private set; }

    public DateTimeOffset StartedAt { get; private set; }
    public DateTimeOffset? FinishedAt { get; private set; }

    /// <summary>Кількість рядків за таблицями (jsonb).</summary>
    public string Rows { get; private set; } = "{}";

    /// <summary>Давність джерел (імпорт Org, відсутностей) і кількість пізньої прив'язки (jsonb).</summary>
    public string Sources { get; private set; } = "{}";

    public string Trigger { get; private set; } = SnapshotTriggers.Nightly;
    public Guid? ByUserId { get; private set; }

    /// <summary>Причина ручної перебудови закритого місяця (пише адміністратор; потрапляє в журнал змін).</summary>
    public string? Reason { get; private set; }

    public string? ErrorCode { get; private set; }

    private SnapshotRun() { }

    public SnapshotRun(DateOnly month, string trigger, DateTimeOffset startedAt, Guid? byUserId = null, string? reason = null)
    {
        Month = month;
        Trigger = trigger;
        StartedAt = startedAt;
        ByUserId = byUserId;
        Reason = reason;
    }

    public void Complete(
        string status, IReadOnlyCollection<string> approximate, string factsHash, int lateMapped, bool militaryCounted, string rows, string sources, DateTimeOffset at)
    {
        MilitaryCounted = militaryCounted;
        Status = status;
        Approximate = approximate.Order(StringComparer.Ordinal).ToArray();
        FactsHash = factsHash;
        LateMapped = lateMapped;
        Rows = rows;
        Sources = sources;
        FinishedAt = at;
        ErrorCode = null;
    }

    public void Fail(string errorCode, DateTimeOffset at)
    {
        Status = SnapshotStatuses.Failed;
        ErrorCode = errorCode;
        FinishedAt = at;
    }
}

// ---- Рядки знімків: без імен і сум, пишуться пакетом (SnapshotWriter, COPY), у журнал змін не потрапляють. ----

public sealed class EnterpriseMonth
{
    public DateOnly Month { get; init; }
    public Guid EnterpriseId { get; init; }
    public string Name { get; init; } = "";
    public string? Segment { get; init; }
}

public sealed class DepartmentMonth
{
    public DateOnly Month { get; init; }
    public Guid DepartmentId { get; init; }
    public Guid? ParentId { get; init; }
    public string Path { get; init; } = "/";

    /// <summary>Глибина від кореня підприємства (корінь = 0).</summary>
    public int Depth { get; init; }

    public string Name { get; init; } = "";
    public Guid EnterpriseId { get; init; }
}

public sealed class PositionMonth
{
    public DateOnly Month { get; init; }
    public Guid PositionId { get; init; }
    public string Name { get; init; } = "";
    public string? Category { get; init; }
    public string? Function { get; init; }
}

public sealed class StaffingMonth
{
    public DateOnly Month { get; init; }
    public Guid StaffingUnitId { get; init; }
    public Guid DepartmentId { get; init; }
    public Guid PositionId { get; init; }
    public decimal Rate { get; init; }

    /// <summary>min(ставка, Σ FTE активних на кінець місяця відносин одиниці); перераховується щоночі.</summary>
    public decimal FilledFte { get; init; }

    /// <summary>Σ FTE активних на кінець місяця відносин одиниці без обмеження ставкою: понад ставку — заміщення й понадштатні.</summary>
    public decimal ActiveFte { get; init; }

    /// <summary>З <see cref="ActiveFte"/> — у тривалій відсутності; показується лише агрегатами чутливої метрики <c>absent_rates</c>.</summary>
    public decimal HeldFte { get; init; }
}

/// <summary>
/// Трудові відносини × місяць. Заморожені після закриття: <see cref="StaffingUnitId"/>, <see cref="Fte"/>, <see cref="EmploymentType"/>. Похідні від заморожених
/// довідників: підрозділ, підприємство, посада, сегмент, функція, категорія. Решта — датовані факти, перераховуються щоночі.
/// </summary>
public sealed class EmploymentMonth
{
    public DateOnly Month { get; init; }
    public Guid EmploymentId { get; init; }
    public Guid StaffingUnitId { get; init; }
    public decimal Fte { get; init; }
    public string? EmploymentType { get; init; }
    public Guid DepartmentId { get; init; }
    public Guid EnterpriseId { get; init; }
    public Guid PositionId { get; init; }
    public string? Segment { get; init; }
    public string? Function { get; init; }
    public string? Category { get; init; }
    public Guid PersonId { get; init; }

    /// <summary>Перший і останній активний день у місяці (для поточного — не пізніше сьогодні).</summary>
    public DateOnly ActiveFrom { get; init; }
    public DateOnly ActiveTo { get; init; }

    /// <summary>Активні на кінець місяця (для поточного — на сьогодні).</summary>
    public bool ActiveEnd { get; init; }

    /// <summary>Справжній прийом у місяці (не переведення й не друге сумісництво).</summary>
    public DateOnly? HiredOn { get; init; }

    public DateOnly TenureStart { get; init; }

    /// <summary>Звільнення в місяці (не переведення).</summary>
    public DateOnly? LeftOn { get; init; }

    /// <summary><c>voluntary</c>, <c>involuntary</c>, <c>unknown</c>.</summary>
    public string? ExitKind { get; init; }

    /// <summary>Код причини звільнення зі справи Onboarding: показується лише агрегатами з порогом.</summary>
    [Sensitive] public string? ExitReason { get; init; }

    public int AbsentDays { get; init; }

    /// <summary>На кінець місяця триває довга відсутність (не коротша за поріг) або декрет.</summary>
    public bool LongAbsenceEnd { get; init; }

    /// <summary>Години понад норму з табеля; null — працівника в табелі місяця немає. Показуються лише агрегатами з порогом (Q-325).</summary>
    [Sensitive] public decimal? OvertimeHours { get; init; }

    /// <summary>Пізній прийом у закритому місяці, штатної одиниці якого немає в знімку місяця: прив'язка — з поточного Org.</summary>
    public bool LateMapped { get; init; }
}

public sealed class VacancyMonth
{
    public DateOnly Month { get; init; }
    public Guid VacancyId { get; init; }
    public Guid DepartmentId { get; init; }
    public Guid EnterpriseId { get; init; }
    public int Openings { get; init; }
    public int Hired { get; init; }
    public DateOnly OpenedOn { get; init; }
    public DateOnly? ClosedOn { get; init; }
    public bool OpenEnd { get; init; }
    public int? AgeDaysEnd { get; init; }
}

/// <summary>Військові лічильники підприємства на кінець місяця (ADR-0017: лише агрегати, без осіб).</summary>
public sealed class MilitaryMonth
{
    public DateOnly Month { get; init; }
    public Guid EnterpriseId { get; init; }
    public int Liable { get; init; }
    public int Reserved { get; init; }
    public int ReservedEnding60 { get; init; }
    public int Mobilized { get; init; }
    public int DemobilizedActive { get; init; }

    /// <summary>З чинною відстрочкою (Q-324); null — місяць побудовано до появи цих даних.</summary>
    public int? Deferred { get; init; }
}

/// <summary>Своя квота бронювання підприємства, % військовозобов'язаних (Q-323); рядка немає — діє спільна <c>reports.military-quota-pct</c>.</summary>
public sealed class MilitaryQuota : Entity
{
    public Guid EnterpriseId { get; private set; }
    public int Percent { get; private set; }

    private MilitaryQuota() { }

    public MilitaryQuota(Guid enterpriseId, int percent) => (Id, EnterpriseId, Percent) = (Guid.CreateVersion7(), enterpriseId, percent);

    public void Set(int percent) => Percent = percent;
}
