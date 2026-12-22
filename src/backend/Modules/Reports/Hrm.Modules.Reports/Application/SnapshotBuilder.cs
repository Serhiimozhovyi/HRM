using System.Text.Json;
using Hrm.Modules.HrAdmin.Contracts.Metrics;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Modules.Reports.Contracts;
using Hrm.Modules.Reports.Domain;
using Hrm.Modules.Reports.Infrastructure;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.Reports.Application;

/// <summary>Що будувати: нічний повний прохід, лише відкриті місяці (після імпорту Org) або ручна перебудова одного місяця.</summary>
public enum SnapshotScope { Nightly, OpenMonths, Manual }

public sealed record SnapshotRequest(SnapshotScope Scope, string Trigger, Guid? ManualRunId = null);

/// <summary>Результат проходу: <see cref="Busy"/> — замок зайнятий (інша побудова), нічого не зроблено.</summary>
public sealed record SnapshotResult(bool Busy, IReadOnlyList<DateOnly> Written, IReadOnlyList<DateOnly> Skipped, IReadOnlyList<DateOnly> Failed);

/// <summary>Стан збереженого місяця: останній успішний рядок <c>snapshot_run</c>.</summary>
internal sealed record MonthState(DateOnly Month, string Status, string? FactsHash, string[] Approximate, bool Military, DateTimeOffset? BuiltAt);

/// <summary>
/// Побудова знімків (TDD «HR-метрики й ФОП», «Побудова знімка», правило «Пізні виправлення»). Замок <c>pg_try_advisory_lock(reports.snapshot)</c>
/// на з'єднанні контексту на весь прохід. Відкриті місяці (поточний і попередній до дня закриття) будуються повністю з поточного Org; у день закриття
/// попередній після перебудови стає <c>closed</c>. Закриті — лише датовані факти над замороженими довідниками, без запису, якщо хеш фактів не змінився.
/// Перший прохід будує <c>reports.backfill-months</c> місяців з позначками наближеності. Факти читаються один раз за весь діапазон (keyset-сторінки).
/// </summary>
internal sealed class SnapshotBuilder(
    ReportsDbContext db, SnapshotWriter writer, ReportsSettings settings, IFeatureToggles toggles, TimeProvider time,
    IMetricFacts metricFacts, IAbsenceFacts absenceFacts, IOvertimeFacts overtimeFacts, IExitFacts exitFacts, IVacancyFacts vacancyFacts, IMilitaryAggregates military,
    IOrgOverview orgOverview, ICorrelation correlation, ILogger<SnapshotBuilder> log)
{
    public const string LockKey = "reports.snapshot";
    public const int PageSize = 2000;
    private static readonly TimeZoneInfo Kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    public DateOnly Today() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), Kyiv).DateTime);

    public static DateOnly MonthOf(DateOnly day) => new(day.Year, day.Month, 1);

    /// <summary>Відкритий за датою: поточний місяць і попередній до дня закриття (виключно).</summary>
    public static bool OpenByDate(DateOnly month, DateOnly today, int closeDay)
    {
        var current = MonthOf(today);
        return month == current || (month == current.AddMonths(-1) && today.Day < closeDay);
    }

    public async Task<bool> TryLock(CancellationToken ct) =>
        await db.Database.SqlQuery<bool>($"select pg_try_advisory_lock(hashtext({LockKey})) as \"Value\"").SingleAsync(ct);

    public async Task Unlock() =>
        await db.Database.SqlQuery<bool>($"select pg_advisory_unlock(hashtext({LockKey})) as \"Value\"").SingleAsync(CancellationToken.None);

    /// <summary>
    /// Чи триває побудова зараз (замок зайнятий) — за <c>pg_locks</c>, без захвату замка: пробний захват на мить займав би замок, і нічний прохід чи обробник
    /// імпорту, що стартують у цю мить, пропустили б роботу. Ключ <c>pg_advisory_lock(bigint)</c> лежить у <c>classid</c> (старші 32 біти) й <c>objid</c>
    /// (молодші), <c>objsubid = 1</c>.
    /// </summary>
    public async Task<bool> IsRunning(CancellationToken ct) =>
        await db.Database.SqlQuery<bool>($"""
            select exists (
                select 1 from pg_locks l
                where l.locktype = 'advisory' and l.granted and l.objsubid = 1
                  and l.database = (select oid from pg_database where datname = current_database())
                  and l.classid::bigint = ((hashtext({LockKey})::bigint >> 32) & 4294967295)
                  and l.objid::bigint = (hashtext({LockKey})::bigint & 4294967295)) as "Value"
            """).SingleAsync(ct);

    /// <summary>Рядок <c>building</c>, старший за цей строк, вважається завислим (процес упав до завершення) і закривається як <c>failed</c>.</summary>
    public static readonly TimeSpan StaleBuilding = TimeSpan.FromMinutes(30);

    public const string StaleErrorCode = "build_timeout";

    /// <summary>
    /// Завислі ручні перебудови (<c>building</c> старші за <see cref="StaleBuilding"/>) — <c>failed</c> з кодом <see cref="StaleErrorCode"/>: інакше рядок
    /// назавжди займав би єдине місце <c>building</c> (частковий унікальний індекс) і блокував нові перебудови. Повертає кількість закритих рядків.
    /// </summary>
    public async Task<int> FailStaleBuilding(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var edge = now - StaleBuilding;
        var stale = await db.Runs.Where(r => r.Status == SnapshotStatuses.Building && r.StartedAt < edge).ToListAsync(ct);
        foreach (var run in stale) run.Fail(StaleErrorCode, now);
        if (stale.Count > 0)
        {
            await db.SaveChangesAsync(ct);
            log.LogWarning("Знімок HR-метрик: завислих перебудов закрито {Count}", stale.Count);
        }
        return stale.Count;
    }

    internal async Task<IReadOnlyDictionary<DateOnly, MonthState>> States(CancellationToken ct)
    {
        var runs = await db.Runs.AsNoTracking().Where(r => r.Status == SnapshotStatuses.Open || r.Status == SnapshotStatuses.Closed)
            .Select(r => new { r.Month, r.Status, r.FactsHash, r.Approximate, r.FinishedAt, r.Id, r.MilitaryCounted }).ToListAsync(ct);
        return runs.GroupBy(r => r.Month).ToDictionary(g => g.Key, g =>
        {
            var last = g.OrderByDescending(r => r.FinishedAt).ThenByDescending(r => r.Id).First();
            return new MonthState(g.Key, last.Status, last.FactsHash, last.Approximate, last.MilitaryCounted, last.FinishedAt);
        });
    }

    private enum Mode { Full, FactsOnly }

    /// <summary>
    /// План місяця. <see cref="Military"/>: true — рахувати військові лічильники заново, false — лишити збережені (<see cref="KeepMilitary"/> — чи вони є).
    /// </summary>
    private sealed record Plan(
        DateOnly Month, Mode Mode, bool Close, bool Refreeze, IReadOnlyList<string> Approximate, bool Military, string? StoredHash, bool KeepMilitary,
        bool Backfill = false);

    public async Task<SnapshotResult> Run(SnapshotRequest request, CancellationToken ct)
    {
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            if (!await TryLock(ct))
            {
                log.LogInformation("Знімок HR-метрик: триває інша побудова, пропуск ({Trigger})", request.Trigger);
                return new SnapshotResult(true, [], [], []);
            }
            try { return await RunLocked(request, ct); }
            finally { await Unlock(); }
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }

    private async Task<SnapshotResult> RunLocked(SnapshotRequest request, CancellationToken ct)
    {
        var config = await settings.Read(ct);
        var today = Today();
        var current = MonthOf(today);
        var oldest = current.AddMonths(-(config.RetentionMonths - 1));
        var states = await States(ct);
        var militaryOn = await toggles.IsEnabled(ReportsFeatureKeys.Military, ct);
        SnapshotRun? manualRun = null;

        var plans = new List<Plan>();
        if (request.Scope == SnapshotScope.Manual)
        {
            manualRun = await db.Runs.FirstOrDefaultAsync(r => r.Id == request.ManualRunId, ct);
            if (manualRun is null || manualRun.Status != SnapshotStatuses.Building) return new SnapshotResult(false, [], [], []);
            var m = manualRun.Month;
            var stored = states.GetValueOrDefault(m);
            // Збережений закритий місяць лишається закритим, навіть якщо день закриття пізніше перенесли.
            var open = OpenByDate(m, today, config.CloseDay) && stored?.Status != SnapshotStatuses.Closed;
            // Закритий місяць «з нуля»: довідники заморожуються наново з поточного Org (позначка structure), військові лічильники лишаються.
            var approximate = open ? [] : (stored?.Approximate ?? []).Append(ApproximateFlags.Structure).Distinct().ToList();
            if (!open && stored is null) approximate.Add(ApproximateFlags.MilitaryNoHistory);
            plans.Add(new Plan(m, Mode.Full, !open, true, approximate.Distinct().ToList(), open, null, stored?.Military == true));
        }
        else
        {
            IEnumerable<DateOnly> months;
            if (request.Scope == SnapshotScope.OpenMonths)
                months = new[] { current.AddMonths(-1), current }
                    .Where(m => OpenByDate(m, today, config.CloseDay) && m >= oldest && states.GetValueOrDefault(m)?.Status != SnapshotStatuses.Closed);
            else
            {
                // Перший прохід (збережено лише відкриті місяці, напр. після імпорту Org) — бекфіл; далі — від найстаршого збереженого місяця
                // (датовані факти закритих місяців перераховуються щоночі).
                var history = states.Keys.Where(m => m < current.AddMonths(-1)).ToList();
                var first = history.Count == 0 ? current.AddMonths(-config.BackfillMonths) : history.Min();
                if (first > current.AddMonths(-1)) first = current.AddMonths(-1);
                if (first < oldest) first = oldest;
                months = Enumerable.Range(0, (current.Year - first.Year) * 12 + current.Month - first.Month + 1).Select(i => first.AddMonths(i));
            }
            foreach (var m in months)
            {
                var stored = states.GetValueOrDefault(m);
                // Збережений закритий місяць лишається закритим (лише датовані факти), навіть якщо день закриття пізніше перенесли.
                var open = OpenByDate(m, today, config.CloseDay) && stored?.Status != SnapshotStatuses.Closed;
                if (open) plans.Add(new Plan(m, Mode.Full, false, true, [], true, null, false));
                else if (stored is null)
                    plans.Add(new Plan(m, Mode.Full, true, true, [ApproximateFlags.MilitaryNoHistory, ApproximateFlags.Structure], false, null, false, Backfill: true));
                else if (stored.Status == SnapshotStatuses.Open)
                    // День закриття (або пропущена ніч): місяць перебудовується з поточного Org і заморожується.
                    plans.Add(new Plan(m, Mode.Full, true, true, stored.Approximate, true, null, false));
                else
                    plans.Add(new Plan(m, Mode.FactsOnly, true, false, stored.Approximate, false, stored.FactsHash, stored.Military));
            }
        }
        if (plans.Count == 0) return new SnapshotResult(false, [], [], []);

        var from = plans.Min(p => p.Month);
        var to = SnapshotCalculator.EffectiveEnd(plans.Max(p => p.Month), today);
        var spans = await LoadSpans(from, to, ct);
        var separations = (await exitFacts.ListSeparations(from, to, ct))
            .Select(s => new Separation(s.EmploymentId, s.PersonId, s.LastDay, s.Category, s.ReasonCode, s.LegalBasis)).ToList();
        var vacancies = (await vacancyFacts.List(from, to, ct))
            .Select(v => new VacancySpan(v.VacancyId, v.DepartmentId, v.Openings, v.Hired, v.OpenedOn, v.ClosedOn)).ToList();
        var currentOrg = await CurrentOrg(ct);
        var sources = await Sources(ct);

        var written = new List<DateOnly>();
        var skipped = new List<DateOnly>();
        var failed = new List<DateOnly>();
        foreach (var plan in plans.OrderBy(p => p.Month))
        {
            var startedAt = time.GetUtcNow();
            try
            {
                MonthDictionaries dictionaries;
                IReadOnlyDictionary<Guid, FrozenEmployment>? frozen = null;
                MonthDictionaryRows? dictionaryRows = null;
                if (plan.Refreeze)
                {
                    dictionaries = currentOrg.Dictionaries;
                    dictionaryRows = currentOrg.RowsFor(plan.Month);
                }
                else
                {
                    dictionaries = await FrozenDictionaries(plan.Month, ct);
                    frozen = await FrozenEmployments(plan.Month, ct);
                }
                var monthSpans = spans.Where(s => s.Start <= SnapshotCalculator.EffectiveEnd(plan.Month, today) && (s.End is null || s.End >= plan.Month.AddDays(-1))).ToList();
                // IsLeaving і RealHires бачать усі відносини особи (сусідні місяці), тож передаємо всі відносини осіб місяця.
                var persons = monthSpans.Select(s => s.PersonId).ToHashSet();
                var personSpans = spans.Where(s => persons.Contains(s.PersonId)).ToList();
                // Відсутності — лише за місяць плану (Org агрегує дні в SQL): у пам'яті не тримається все вікно відсутностей.
                var absences = await LoadAbsences(plan.Month, plan.Month, today, config.LongAbsenceDays, ct);
                var overtime = (await overtimeFacts.ListMonth(plan.Month, ct)).ToDictionary(o => o.EmploymentId, o => o.Hours);
                var facts = SnapshotCalculator.Compute(plan.Month, today, personSpans, frozen, dictionaries, currentOrg.Dictionaries, separations, absences, vacancies, config.Maps, overtime);
                if (plan.Mode == Mode.FactsOnly && plan.StoredHash == facts.FactsHash)
                {
                    skipped.Add(plan.Month);
                    continue;
                }

                // Військові лічильники: рахуються для відкритого місяця й у день закриття (тогл reports.military і шлюз HR Admin); інакше лишаються збережені.
                IReadOnlyList<MilitaryMonth>? militaryRows = null;
                var militaryCounted = plan.KeepMilitary;
                if (plan.Military)
                {
                    militaryRows = militaryOn ? await MilitaryRows(plan.Month, today, ct) : null;
                    militaryCounted = militaryRows is not null;
                    militaryRows ??= [];
                }
                else if (plan.Backfill) militaryRows = [];

                var run = manualRun ?? new SnapshotRun(plan.Month, plan.Backfill ? SnapshotTriggers.Backfill : request.Trigger, startedAt);
                var approximate = plan.Approximate.ToList();
                var rows = JsonSerializer.Serialize(new
                {
                    employments = facts.Employments.Count, staffing = facts.Staffing.Count, vacancies = facts.Vacancies.Count,
                    military = militaryCounted ? militaryRows?.Count : null, dictionaries = dictionaryRows is null ? null : (int?)dictionaryRows.Departments.Count
                });
                var src = JsonSerializer.Serialize(new { orgImportedAt = sources.Org, absencesImportedAt = sources.Absences, lateMapped = facts.LateMapped });
                run.Complete(plan.Close ? SnapshotStatuses.Closed : SnapshotStatuses.Open, approximate, facts.FactsHash, facts.LateMapped, militaryCounted, rows, src, time.GetUtcNow());
                await writer.WriteMonth(plan.Month, facts, dictionaryRows, militaryRows, run, ct);
                written.Add(plan.Month);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError("Знімок HR-метрик {Month:yyyy-MM}: збій побудови ({Error})", plan.Month, ex.GetType().Name);
                failed.Add(plan.Month);
                db.ChangeTracker.Clear();
                var run = manualRun is null ? new SnapshotRun(plan.Month, request.Trigger, startedAt)
                    : await db.Runs.FirstAsync(r => r.Id == manualRun.Id, CancellationToken.None);
                run.Fail("build_failed", time.GetUtcNow());
                if (manualRun is null) db.Runs.Add(run);
                await db.SaveChangesAsync(CancellationToken.None);
            }
        }

        if (written.Count > 0)
        {
            db.Publish(new HrSnapshotBuilt(written), time, correlation.Id);
            await db.SaveChangesAsync(ct);
        }
        log.LogInformation("Знімок HR-метрик ({Trigger}): записано {Written}, без змін {Skipped}, збоїв {Failed}", request.Trigger, written.Count, skipped.Count, failed.Count);
        return new SnapshotResult(false, written, skipped, failed);
    }

    private async Task<List<MetricSpan>> LoadSpans(DateOnly from, DateOnly to, CancellationToken ct)
    {
        var all = new List<MetricSpan>();
        Guid? after = null;
        do
        {
            var page = await metricFacts.ListSpans(from, to, after, PageSize, ct);
            all.AddRange(page.Items);
            after = page.NextAfterPersonId;
        } while (after is not null);
        return all;
    }

    private async Task<Dictionary<(Guid, DateOnly), AbsenceDays>> LoadAbsences(DateOnly from, DateOnly to, DateOnly today, int longDays, CancellationToken ct)
    {
        var result = new Dictionary<(Guid, DateOnly), AbsenceDays>();
        Guid? after = null;
        do
        {
            var page = await absenceFacts.ListAbsenceDays(from, to, today, longDays, after, PageSize, ct);
            foreach (var a in page.Items) result[(a.EmploymentId, a.Month)] = new AbsenceDays(a.AbsentDays, a.LongAtMonthEnd);
            after = page.NextAfterEmploymentId;
        } while (after is not null);
        return result;
    }

    private sealed record CurrentOrgData(MonthDictionaries Dictionaries, IReadOnlyList<MetricEnterprise> Enterprises, IReadOnlyList<MetricDepartment> Departments,
        IReadOnlyList<MetricPosition> Positions)
    {
        public MonthDictionaryRows RowsFor(DateOnly month) => new(
            Enterprises.Select(e => new EnterpriseMonth { Month = month, EnterpriseId = e.Id, Name = e.Name, Segment = e.Segment }).ToList(),
            Departments.Select(d => new DepartmentMonth
            {
                Month = month, DepartmentId = d.Id, ParentId = d.ParentId, Path = d.Path, Depth = SnapshotCalculator.Depth(d.Path), Name = d.Name, EnterpriseId = d.EnterpriseId
            }).ToList(),
            Positions.Select(p => new PositionMonth { Month = month, PositionId = p.Id, Name = p.Name, Category = p.Category, Function = p.Function }).ToList());
    }

    private async Task<CurrentOrgData> CurrentOrg(CancellationToken ct)
    {
        var units = await metricFacts.ListStaffingUnits(ct);
        var departments = await metricFacts.ListDepartments(ct);
        var positions = await metricFacts.ListPositions(ct);
        var enterprises = await metricFacts.ListEnterprises(ct);
        return new CurrentOrgData(new MonthDictionaries(
            units.ToDictionary(u => u.Id, u => new StaffingRef(u.DepartmentId, u.PositionId, u.Rate)),
            departments.ToDictionary(d => d.Id, d => new DepartmentRef(d.EnterpriseId)),
            positions.ToDictionary(p => p.Id, p => new PositionRef(p.Category, p.Function)),
            enterprises.ToDictionary(e => e.Id, e => e.Segment)), enterprises, departments, positions);
    }

    private async Task<MonthDictionaries> FrozenDictionaries(DateOnly month, CancellationToken ct)
    {
        var staffing = await db.StaffingMonths.AsNoTracking().Where(s => s.Month == month)
            .Select(s => new { s.StaffingUnitId, s.DepartmentId, s.PositionId, s.Rate }).ToListAsync(ct);
        var departments = await db.DepartmentMonths.AsNoTracking().Where(d => d.Month == month).Select(d => new { d.DepartmentId, d.EnterpriseId }).ToListAsync(ct);
        var positions = await db.PositionMonths.AsNoTracking().Where(p => p.Month == month).Select(p => new { p.PositionId, p.Category, p.Function }).ToListAsync(ct);
        var enterprises = await db.EnterpriseMonths.AsNoTracking().Where(e => e.Month == month).Select(e => new { e.EnterpriseId, e.Segment }).ToListAsync(ct);
        return new MonthDictionaries(
            staffing.ToDictionary(s => s.StaffingUnitId, s => new StaffingRef(s.DepartmentId, s.PositionId, s.Rate)),
            departments.ToDictionary(d => d.DepartmentId, d => new DepartmentRef(d.EnterpriseId)),
            positions.ToDictionary(p => p.PositionId, p => new PositionRef(p.Category, p.Function)),
            enterprises.ToDictionary(e => e.EnterpriseId, e => e.Segment));
    }

    private async Task<Dictionary<Guid, FrozenEmployment>> FrozenEmployments(DateOnly month, CancellationToken ct) =>
        await db.EmploymentMonths.AsNoTracking().Where(e => e.Month == month)
            .Select(e => new { e.EmploymentId, e.StaffingUnitId, e.Fte, e.EmploymentType, e.OvertimeHours })
            .ToDictionaryAsync(e => e.EmploymentId, e => new FrozenEmployment(e.StaffingUnitId, e.Fte, e.EmploymentType, e.OvertimeHours), ct);

    /// <summary>Лічильники на кінець місяця; null — шлюз військового обліку HR Admin вимкнено.</summary>
    private async Task<IReadOnlyList<MilitaryMonth>?> MilitaryRows(DateOnly month, DateOnly today, CancellationToken ct)
    {
        var counts = await military.CountsByEnterprise(SnapshotCalculator.EffectiveEnd(month, today), ct);
        return counts?.Select(c => new MilitaryMonth
        {
            Month = month, EnterpriseId = c.EnterpriseId, Liable = c.Liable, Reserved = c.Reserved, ReservedEnding60 = c.ReservedEnding60, Mobilized = c.Mobilized, Deferred = c.Deferred,
            DemobilizedActive = c.DemobilizedActive
        }).ToList();
    }

    private async Task<(DateTimeOffset? Org, DateTimeOffset? Absences)> Sources(CancellationToken ct) =>
        ((await orgOverview.GetDataFreshness(null, OrgDataset.Structure, ct)).ImportedAt,
         (await orgOverview.GetDataFreshness(null, OrgDataset.Absences, ct)).ImportedAt);
}
