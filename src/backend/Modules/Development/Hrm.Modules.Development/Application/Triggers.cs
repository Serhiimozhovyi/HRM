using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.Development.Application;

/// <summary>Підсумок проходу: <see cref="Busy"/> — замок зайнятий, нічого не зроблено; <see cref="RunId"/> null — модуль вимкнено.</summary>
public sealed record TriggerRunResult(bool Busy, Guid? RunId, string? Status, int Hires, int Transfers, int Managers);

/// <summary>
/// Прохід виявлення тригерів (ADR-0023, TDD «Правила й тригери»). Замок <c>pg_try_advisory_lock(develop.triggers)</c> на з'єднанні контексту на весь прохід
/// (як знімки Reports): зайнято — пропуск, наступний запуск наздожене. Знімок <c>placement_seen</c> оновлюється завжди (з тоглом <c>development</c>), події
/// пишуться лише з <c>development.rules</c>. Сторінки Org по 500 осіб; кожна сторінка — одна транзакція (знімок, події, видалення під keyset).
/// </summary>
internal sealed class TriggerDetector(
    DevelopmentDbContext db, IEmploymentFacts facts, IFeatureToggles toggles, ISettings settings, TimeProvider time, ILogger<TriggerDetector> log)
{
    public const string LockKey = "develop.triggers";
    public const int PageSize = 500;

    /// <summary>Рядок <c>running</c>, старший за цей строк, наступний запуск закриває як <c>failed</c> (процес упав до завершення).</summary>
    public static readonly TimeSpan StaleRunning = TimeSpan.FromMinutes(30);

    public async Task<TriggerRunResult> Run(string reason, CancellationToken ct)
    {
        if (!await toggles.IsEnabled(DevelopmentFeatureKeys.Module, ct)) return new TriggerRunResult(false, null, null, 0, 0, 0);
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            if (!await db.Database.SqlQuery<bool>($"select pg_try_advisory_lock(hashtext({LockKey})) as \"Value\"").SingleAsync(ct))
            {
                log.LogInformation("Тригери розвитку: триває інший прохід, пропуск ({Reason})", reason);
                return new TriggerRunResult(true, null, null, 0, 0, 0);
            }
            try { return await RunLocked(reason, ct); }
            finally { await db.Database.SqlQuery<bool>($"select pg_advisory_unlock(hashtext({LockKey})) as \"Value\"").SingleAsync(CancellationToken.None); }
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }

    private async Task<TriggerRunResult> RunLocked(string reason, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var today = Kyiv.DateOf(now);
        foreach (var stale in await db.TriggerRuns.Where(r => r.Status == TriggerRunStatuses.Running && r.StartedAt < now - StaleRunning).ToListAsync(ct))
            stale.Fail(now);
        var emit = await toggles.IsEnabled(DevelopmentFeatureKeys.Rules, ct);
        var lookback = await DevelopmentSettings.Bounded(settings, DevelopmentSettings.HireLookbackDays, DevelopmentSettings.DefaultHireLookbackDays, 1, 120, log, ct);
        var threshold = await DevelopmentSettings.Bounded(settings, DevelopmentSettings.ConfirmAbove, DevelopmentSettings.DefaultConfirmAbove, 1, 5000, log, ct);
        var categories = TriggerDiff.ParseCategories(await settings.Get(DevelopmentSettings.ManagerCategories, "", ct));
        var run = new TriggerRun(reason, now);
        db.TriggerRuns.Add(run);
        await db.SaveChangesAsync(ct);
        try
        {
            var firstRun = !await db.PlacementSeen.AnyAsync(ct);
            var hires = (await facts.ListNewHires(today.AddDays(-lookback), today, ct))
                .GroupBy(h => h.PersonId).ToDictionary(g => g.Key, g => g.OrderByDescending(h => h.StartDate).ThenBy(h => h.EmploymentId.ToString("N"), StringComparer.Ordinal).First());
            Guid? after = null;
            while (true)
            {
                var page = await facts.ListMainPlacements(after, PageSize, today, ct);
                if (page.Count == 0)
                {
                    if (after is { } last) await DeleteAfter(last, ct);
                    else if (!firstRun)
                    {
                        // Порожня відповідь Org не стирає знімок: прохід — failed, знімок не чіпаємо.
                        log.LogWarning("Тригери розвитку: Org не віддав жодного місця роботи при непорожньому знімку; прохід {RunId} — failed", run.Id);
                        run.Fail(time.GetUtcNow());
                        await db.SaveChangesAsync(ct);
                        return new TriggerRunResult(false, run.Id, run.Status, run.Hires, run.Transfers, run.Managers);
                    }
                    break;
                }
                var (h, t, m) = await Page(run.Id, page, after ?? Guid.Empty, hires, categories, firstRun, emit, today, ct);
                run.Count(h, t, m);
                after = page[^1].PersonId;
            }
            var guarded = LearningTriggers.Guarded.ToList();
            var anyGuarded = await db.Rules.AnyAsync(r => r.Status == RuleStatuses.Active && guarded.Contains(r.Trigger), ct);
            run.Finish(TriggerGuard.Holds(run.Transfers, run.Managers, threshold, anyGuarded), time.GetUtcNow());
            await db.SaveChangesAsync(ct);
            log.LogInformation("Тригери розвитку: прохід {RunId} {Status}: прийомів {Hires}, переведень {Transfers}, керівників {Managers}", run.Id, run.Status, run.Hires,
                run.Transfers, run.Managers);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError("Тригери розвитку: прохід {RunId} упав ({ErrorType})", run.Id, ex.GetType().Name);
            db.ChangeTracker.Clear();
            var failed = await db.TriggerRuns.FirstAsync(r => r.Id == run.Id, CancellationToken.None);
            failed.Count(run.Hires - failed.Hires, run.Transfers - failed.Transfers, run.Managers - failed.Managers);
            failed.Fail(time.GetUtcNow());
            await db.SaveChangesAsync(CancellationToken.None);
            return new TriggerRunResult(false, run.Id, failed.Status, failed.Hires, failed.Transfers, failed.Managers);
        }
        return new TriggerRunResult(false, run.Id, run.Status, run.Hires, run.Transfers, run.Managers);
    }

    /// <summary>
    /// Сторінка з межами <c>(prev, last]</c>: звірка кожної особи, запис подій <c>on conflict (source_ref) do nothing</c> і видалення рядків знімка осіб, яких
    /// у межах сторінки вже немає серед активних. Усе — одна транзакція: знімок не оновиться без подій.
    /// </summary>
    private async Task<(int Hires, int Transfers, int Managers)> Page(Guid runId, IReadOnlyList<MainPlacement> page, Guid prev, Dictionary<Guid, NewHire> hires,
        IReadOnlySet<string> categories, bool firstRun, bool emit, DateOnly today, CancellationToken ct)
    {
        var ids = page.Select(p => p.PersonId).ToArray();
        var seen = await db.PlacementSeen.Where(s => ids.Contains(s.PersonId)).ToDictionaryAsync(s => s.PersonId, ct);
        var now = time.GetUtcNow();
        var events = new List<DetectedTrigger>();
        foreach (var p in page)
        {
            var observed = new ObservedPlacement(p.PersonId, p.EmploymentId, p.DepartmentId, p.PositionId, TriggerDiff.IsManager(p.IsDepartmentHead, p.PositionCategory, categories));
            var hire = hires.TryGetValue(p.PersonId, out var h) ? new HireInfo(h.EmploymentId, h.StartDate) : null;
            var row = seen.GetValueOrDefault(p.PersonId);
            var diff = TriggerDiff.Detect(observed, row?.Snapshot, hire, firstRun, today);
            if (row is null) db.PlacementSeen.Add(new PlacementSeenRow(p.PersonId, diff.Snapshot, now));
            else if (diff.SnapshotChanged) row.Set(diff.Snapshot, now);
            if (emit) events.AddRange(diff.Events);
        }
        int hiresCount = 0, transfers = 0, managers = 0;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            await db.SaveChangesAsync(ct);
            foreach (var e in events)
            {
                var inserted = await db.Database.ExecuteSqlAsync($"""
                    insert into develop.trigger_event (id, run_id, trigger, source_ref, person_id, employment_id, department_id, position_id, prev_position_id, occurred_on, detected_at, created_at)
                    values ({Guid.CreateVersion7()}, {runId}, {e.Trigger}, {e.SourceRef}, {e.PersonId}, {e.EmploymentId}, {e.DepartmentId}, {e.PositionId}, {e.PrevPositionId}, {e.OccurredOn}, {now}, {now})
                    on conflict (source_ref) do nothing
                    """, ct);
                if (inserted == 0) continue;
                switch (e.Trigger)
                {
                    case LearningTriggers.Hire: hiresCount++; break;
                    case LearningTriggers.Transfer: transfers++; break;
                    default: managers++; break;
                }
            }
            var last = ids[^1];
            await db.Database.ExecuteSqlAsync(
                $"delete from develop.placement_seen where person_id > {prev} and person_id <= {last} and person_id <> all({ids})", ct);
            await tx.CommitAsync(ct);
        }
        foreach (var entry in db.ChangeTracker.Entries<PlacementSeenRow>().ToList()) entry.State = EntityState.Detached;
        return (hiresCount, transfers, managers);
    }

    private async Task DeleteAfter(Guid last, CancellationToken ct) =>
        await db.Database.ExecuteSqlAsync($"delete from develop.placement_seen where person_id > {last}", ct);
}

/// <summary>Підрозділи фільтра правила з піддеревом: кеш на один запуск <c>development-sync</c>.</summary>
internal sealed class SubtreeCache
{
    private readonly Dictionary<Guid, HashSet<Guid>> _byRoot = new();

    public async Task<bool> Contains(IOrgDirectory org, IReadOnlyList<Guid> roots, Guid department, CancellationToken ct)
    {
        foreach (var root in roots)
        {
            if (!_byRoot.TryGetValue(root, out var set))
            {
                set = (await org.GetSubtree(root, ct)).ToHashSet();
                set.Add(root);
                _byRoot[root] = set;
            }
            if (set.Contains(department)) return true;
        }
        return false;
    }
}

/// <summary>
/// Застосування однієї події тригера (власний DI-scope і транзакція): правила <c>active</c> з тим самим тригером і <c>activated_at &lt;= detected_at</c>, фільтр
/// підрозділів (з піддеревом) і посад, повторна перевірка на момент застосування, призначення чи запис на програму й рядок <c>rule_application</c>.
/// </summary>
internal sealed class RuleApplier(
    DevelopmentDbContext db, LearningPeople people, AssignmentFactory factory, ProgramEnroller enroller, IOrgDirectory org, TimeProvider time)
{
    public async Task<bool> Apply(Guid eventId, SubtreeCache tree, CancellationToken ct)
    {
        var ev = await db.TriggerEvents.FirstOrDefaultAsync(e => e.Id == eventId && e.ProcessedAt == null, ct);
        if (ev is null) return false;
        var run = await db.TriggerRuns.AsNoTracking().FirstAsync(r => r.Id == ev.RunId, ct);
        if (!TriggerGuard.Applicable(ev.Trigger, run.Status, run.FinishedAt)) return false;
        var now = time.GetUtcNow();
        var rules = (await db.Rules.AsNoTracking().Where(r => r.Status == RuleStatuses.Active && r.Trigger == ev.Trigger && r.ActivatedAt != null).ToListAsync(ct))
            .Where(r => RuleLifecycle.AppliesTo(r.Status, r.ActivatedAt, ev.DetectedAt)).OrderBy(r => r.Id).ToList();
        var done = (await db.RuleApplications.AsNoTracking().Where(a => a.TriggerEventId == ev.Id).Select(a => a.RuleId).ToListAsync(ct)).ToHashSet();
        var matching = new List<AssignmentRule>();
        foreach (var r in rules.Where(r => !done.Contains(r.Id)))
            if ((r.DepartmentIds.Length == 0 || await tree.Contains(org, r.DepartmentIds, ev.DepartmentId, ct)) && (r.PositionIds.Length == 0 || r.PositionIds.Contains(ev.PositionId)))
                matching.Add(r);

        if (matching.Count > 0)
        {
            var placement = (await people.Placements([ev.PersonId], ct)).GetValueOrDefault(ev.PersonId);
            var seen = await db.PlacementSeen.AsNoTracking().FirstOrDefaultAsync(s => s.PersonId == ev.PersonId, ct);
            var stale = RuleRecheck.IsStale(ev.Trigger, ev.PositionId, seen?.Snapshot);
            Guid? user = null;
            var hasKey = false;
            if (placement is { Active: true })
            {
                user = (await people.Users([ev.PersonId], ct)).TryGetValue(ev.PersonId, out var u) ? u : null;
                hasKey = (await people.LearnerKeys([ev.PersonId], ct)).ContainsKey(ev.PersonId);
            }
            var cx = await factory.Begin(ct);
            var createdCourses = new HashSet<Guid>();
            var createdPrograms = new HashSet<Guid>();
            foreach (var rule in matching)
            {
                string outcome;
                Guid? assignmentId = null, enrolmentId = null;
                if (placement is not { Active: true, DepartmentId: not null }) outcome = RuleOutcomes.SkippedInactive;
                else if (stale) outcome = RuleOutcomes.SkippedStale;
                else if (rule.Target == RuleTargets.Course)
                {
                    var course = await db.Courses.FirstAsync(c => c.Id == rule.CourseId, ct);
                    if (course.Status != CourseStatuses.Active) outcome = RuleOutcomes.SkippedTargetArchived;
                    else if (createdCourses.Contains(course.Id) || await db.Assignments.AnyAsync(a => a.PersonId == ev.PersonId && a.CourseId == course.Id
                                 && (a.Status == AssignmentStatuses.Assigned || a.Status == AssignmentStatuses.InProgress), ct))
                        outcome = RuleOutcomes.SkippedExisting;
                    else if (rule.SkipIfCompleted && (await db.Completions.AnyAsync(c => c.PersonId == ev.PersonId && c.CourseId == course.Id, ct)
                                                      || await db.Assignments.AnyAsync(a => a.PersonId == ev.PersonId && a.CourseId == course.Id
                                                                                           && a.Status == AssignmentStatuses.Completed, ct)))
                        outcome = RuleOutcomes.SkippedCompleted;
                    else
                    {
                        var a = factory.Add(cx, course, ev.PersonId, placement, user, hasKey, rule.Kind, AssignmentSources.Rule, rule.Id.ToString(), null, null, rule.DueDays, null);
                        createdCourses.Add(course.Id);
                        assignmentId = a.Id;
                        outcome = RuleOutcomes.Assigned;
                    }
                }
                else
                {
                    var programId = rule.ProgramId!.Value;
                    var program = await db.Programs.AsNoTracking().FirstAsync(p => p.Id == programId, ct);
                    if (program.Status != ProgramStatuses.Active) outcome = RuleOutcomes.SkippedTargetArchived;
                    else if (createdPrograms.Contains(programId)
                             || await db.Enrolments.AnyAsync(e => e.PersonId == ev.PersonId && e.ProgramId == programId && e.Status == EnrolmentStatuses.Active, ct))
                        outcome = RuleOutcomes.SkippedExisting;
                    else if (rule.SkipIfCompleted && await db.Enrolments.AnyAsync(e => e.PersonId == ev.PersonId && e.ProgramId == programId && e.Status == EnrolmentStatuses.Completed, ct))
                        outcome = RuleOutcomes.SkippedCompleted;
                    else
                    {
                        var prepared = await enroller.Prepare(programId, ct);
                        if (prepared.Courses.Count == 0) outcome = RuleOutcomes.SkippedTargetArchived;
                        else
                        {
                            var r = await enroller.Enrol(cx, prepared, ev.PersonId, placement, user, hasKey, cx.Today, EnrolmentSources.Rule, rule.Id.ToString(), null, ct);
                            createdPrograms.Add(programId);
                            foreach (var c in prepared.Courses) createdCourses.Add(c.Course.Id);
                            enrolmentId = r.Enrolment.Id;
                            outcome = RuleOutcomes.Enrolled;
                        }
                    }
                }
                db.RuleApplications.Add(new RuleApplication(rule.Id, ev.Id, outcome, assignmentId, enrolmentId, now));
            }
        }
        // Кожне підхоже правило має рядок застосування: подія оброблена (правила на паузі її вже не отримають).
        ev.Processed(now);
        await db.SaveChangesAsync(ct);
        return true;
    }
}

/// <summary>Імпорт Org (<c>org.imported</c>) → прохід виявлення того ж дня. Замок зайнятий — пропуск (07:00 наздожене). Ідемпотентно: повтор дублів не дає.</summary>
internal sealed class OrgImportedTriggersHandler(DevelopmentDbContext db, TriggerDetector detector) : IIntegrationEventHandler<OrgImported>
{
    public async Task Handle(OrgImported integrationEvent, CancellationToken ct)
    {
        _ = db;
        await detector.Run(TriggerRunReasons.OrgImported, ct);
    }
}
