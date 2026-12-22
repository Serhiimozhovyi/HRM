using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Development.Application;

// ---- DTO правил і проходів ----

public sealed record LearningRuleDto(
    Guid Id, string Title, string Trigger, string Target, Guid? CourseId, Guid? ProgramId, string TargetTitle, string Kind, int? DueDays, IReadOnlyList<Guid> DepartmentIds,
    IReadOnlyList<Guid> PositionIds, bool SkipIfCompleted, string Status, DateTimeOffset? FirstActivatedAt, DateTimeOffset? ActivatedAt, DateTimeOffset CreatedAt, uint Version);

public sealed record LearningRulePageDto(IReadOnlyList<LearningRuleDto> Items, string? NextCursor);

public sealed record LearningRuleBody(
    string? Title, string? Trigger, string? Target, Guid? CourseId, Guid? ProgramId, string? Kind, int? DueDays, IReadOnlyList<Guid>? DepartmentIds,
    IReadOnlyList<Guid>? PositionIds, bool? SkipIfCompleted, uint? Version);

public sealed record LearningRefDto(Guid Id, string? Name);

public sealed record LearningRuleApplicationDto(
    Guid TriggerEventId, string Trigger, LearningRefDto Person, DateOnly OccurredOn, string Outcome, Guid? AssignmentId, Guid? ProgramEnrolmentId, DateTimeOffset At);

public sealed record LearningRuleApplicationPageDto(IReadOnlyList<LearningRuleApplicationDto> Items, string? NextCursor);

/// <summary>
/// Прохід виявлення: <c>ActiveRules</c> — кількість активних правил <c>transfer</c>/<c>manager</c> зараз (на них діє рішення щодо проходу);
/// <c>AwaitingDecision</c> — прохід чекає confirm/discard: <c>held</c> або <c>failed</c> з необробленими <c>transfer</c>/<c>manager</c>.
/// </summary>
public sealed record LearningTriggerRunDto(
    Guid Id, string Reason, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, string Status, int Hires, int Transfers, int Managers, int ActiveRules,
    DateTimeOffset? DecidedAt, uint Version, bool AwaitingDecision);

public sealed record LearningTriggerRunPageDto(IReadOnlyList<LearningTriggerRunDto> Items, string? NextCursor);

public sealed record LearningTriggerEventDto(
    Guid Id, string Trigger, LearningRefDto Person, LearningRefDto Department, LearningRefDto Position, LearningRefDto? PreviousPosition, DateOnly OccurredOn,
    DateTimeOffset DetectedAt, DateTimeOffset? ProcessedAt);

public sealed record LearningTriggerEventPageDto(IReadOnlyList<LearningTriggerEventDto> Items, string? NextCursor);

/// <summary>
/// Правила автопризначення (БВ-4) і проходи виявлення (ADR-0023). Область правила — його фільтр підрозділів: кожен у області
/// <c>development.rule.manage</c>; порожній фільтр («усі») — лише область «все». Чуже правило — 404. Проходи — лише область «все» (інакше 403).
/// </summary>
internal sealed class LearningRules(
    DevelopmentDbContext db, LearningAccess access, LearningPeople people, CursorProtector cursors, IOrgDirectory org, IEmploymentFacts facts, IFeatureToggles toggles, TimeProvider time)
{
    private sealed record IdCursor(Guid Id);

    private sealed record EventCursor(DateTimeOffset At, Guid Id);

    public async Task<LearningRulePageDto> List(string? trigger, string? status, string? cursor, CancellationToken ct)
    {
        var scope = await access.Rules(ct);
        var q = Visible(db.Rules.AsNoTracking(), scope);
        if (!string.IsNullOrEmpty(trigger)) q = q.Where(r => r.Trigger == trigger);
        q = string.IsNullOrEmpty(status) ? q.Where(r => r.Status != RuleStatuses.Archived) : status == "all" ? q : q.Where(r => r.Status == status);
        if (cursors.Unprotect<IdCursor>(cursor) is { } c) q = q.Where(r => r.Id.CompareTo(c.Id) < 0);
        const int take = 50;
        var rows = await q.OrderByDescending(r => r.Id).Take(take + 1).ToListAsync(ct);
        var page = rows.Take(take).ToList();
        return new LearningRulePageDto(await Dtos(page, ct), rows.Count > take ? cursors.Protect(new IdCursor(page[^1].Id)) : null);
    }

    private static IQueryable<AssignmentRule> Visible(IQueryable<AssignmentRule> q, DepartmentScope scope)
    {
        if (scope.Unrestricted) return q;
        var allowed = scope.DepartmentIds.ToArray();
        return q.Where(r => r.DepartmentIds.Length > 0 && r.DepartmentIds.All(d => allowed.Contains(d)));
    }

    public async Task<LearningRuleDto> Get(Guid id, CancellationToken ct) => (await Dtos([await Load(id, await access.Rules(ct), ct, tracking: false)], ct))[0];

    private async Task<AssignmentRule> Load(Guid id, DepartmentScope scope, CancellationToken ct, bool tracking = true)
    {
        var q = tracking ? db.Rules : db.Rules.AsNoTracking();
        var r = await q.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null || !InScope(r, scope)) throw LearningAccess.RuleNotFound();
        return r;
    }

    private static bool InScope(AssignmentRule r, DepartmentScope scope) => scope.Unrestricted || (r.DepartmentIds.Length > 0 && r.DepartmentIds.All(scope.Allows));

    private async Task<List<LearningRuleDto>> Dtos(List<AssignmentRule> rules, CancellationToken ct)
    {
        var ids = rules.Select(r => r.Id).ToList();
        var versions = await db.Rules.AsNoTracking().Where(r => ids.Contains(r.Id)).Select(r => new { r.Id, V = EF.Property<uint>(r, "xmin") }).ToDictionaryAsync(x => x.Id, x => x.V, ct);
        var courseIds = rules.Where(r => r.CourseId != null).Select(r => r.CourseId!.Value).Distinct().ToList();
        var programIds = rules.Where(r => r.ProgramId != null).Select(r => r.ProgramId!.Value).Distinct().ToList();
        var courses = await db.Courses.AsNoTracking().Where(c => courseIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Title, ct);
        var programs = await db.Programs.AsNoTracking().Where(p => programIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Title, ct);
        return rules.Select(r => new LearningRuleDto(r.Id, r.Title, r.Trigger, r.Target, r.CourseId, r.ProgramId,
            (r.CourseId is { } c ? courses.GetValueOrDefault(c) : r.ProgramId is { } p ? programs.GetValueOrDefault(p) : null) ?? "", r.Kind, r.DueDays, r.DepartmentIds,
            r.PositionIds, r.SkipIfCompleted, r.Status, r.FirstActivatedAt, r.ActivatedAt, r.CreatedAt, versions.GetValueOrDefault(r.Id))).ToList();
    }

    public async Task<LearningRuleDto> Create(LearningRuleBody b, CancellationToken ct)
    {
        var scope = await access.Rules(ct);
        var (trigger, target, kind, departments, positions) = await Validate(b, scope, ct);
        var rule = new AssignmentRule(b.Title!, trigger, target, b.CourseId, b.ProgramId, access.Me);
        rule.Configure(kind, b.DueDays, departments, positions, b.SkipIfCompleted ?? true);
        db.Rules.Add(rule);
        await db.SaveChangesAsync(ct);
        return await Get(rule.Id, ct);
    }

    /// <summary>Фільтр, строк, вид і <c>skip_if_completed</c> змінюються з версією; тригер і ціль — лише до першої активації (422 <c>rule_locked</c>).</summary>
    public async Task<LearningRuleDto> Update(Guid id, LearningRuleBody b, CancellationToken ct)
    {
        var scope = await access.Rules(ct);
        var rule = await Load(id, scope, ct);
        if (rule.Status == RuleStatuses.Archived) throw new AppException("rule_status_invalid", "Архівне правило не змінюється.");
        var (trigger, target, kind, departments, positions) = await Validate(b, scope, ct);
        if (b.Version is { } v) db.Entry(rule).Property<uint>("xmin").OriginalValue = v;
        rule.Retarget(trigger, target, b.CourseId, b.ProgramId);
        rule.Rename(b.Title!);
        rule.Configure(kind, b.DueDays, departments, positions, b.SkipIfCompleted ?? rule.SkipIfCompleted);
        db.Touch(rule);
        await db.SaveChangesAsync(ct);
        return await Get(rule.Id, ct);
    }

    public async Task<LearningRuleDto> Move(Guid id, string to, LearningVersionBody? body, CancellationToken ct)
    {
        var scope = await access.Rules(ct);
        var rule = await Load(id, scope, ct);
        if (body?.Version is { } v) db.Entry(rule).Property<uint>("xmin").OriginalValue = v;
        if (to == RuleStatuses.Active && !await TargetActive(rule.Target, rule.CourseId, rule.ProgramId, ct))
            throw new AppException("rule_target_invalid", "Курс чи програма правила в архіві: активація неможлива.");
        rule.Move(to, time.GetUtcNow());
        db.Touch(rule);
        await db.SaveChangesAsync(ct);
        return await Get(rule.Id, ct);
    }

    private async Task<bool> TargetActive(string target, Guid? courseId, Guid? programId, CancellationToken ct) => target == RuleTargets.Course
        ? await db.Courses.AnyAsync(c => c.Id == courseId && c.Status == CourseStatuses.Active, ct)
        : await db.Programs.AnyAsync(p => p.Id == programId && p.Status == ProgramStatuses.Active, ct);

    private async Task<(string Trigger, string Target, string Kind, Guid[] Departments, Guid[] Positions)> Validate(LearningRuleBody b, DepartmentScope scope, CancellationToken ct)
    {
        var title = b.Title?.Trim() ?? "";
        if (title.Length == 0 || title.Length > 200) throw new AppException("rule_title_invalid", "Назва правила — від 1 до 200 символів.");
        // reserve і mentor дають лише пропозицію координатору (ReserveProposals): автопризначення розкрило б номінацію працівнику й наставнику.
        if (b.Trigger is not { } trigger || !LearningTriggers.Supported.Contains(trigger))
            throw new AppException("rule_trigger_invalid", "Оберіть, коли спрацьовує правило.");
        if (LearningTriggers.Proposed.Contains(trigger) && !await toggles.IsEnabled(DevelopmentFeatureKeys.ReserveProposals, ct))
            throw new AppException("rule_trigger_invalid", "Правила для резерву й наставників вимкнено.");
        var target = b.Target ?? "";
        var valid = target switch
        {
            RuleTargets.Course => b.CourseId is { } c && b.ProgramId is null && await db.Courses.AnyAsync(x => x.Id == c && x.Status == CourseStatuses.Active, ct),
            RuleTargets.Program => b.ProgramId is { } p && b.CourseId is null && await db.Programs.AnyAsync(x => x.Id == p && x.Status == ProgramStatuses.Active, ct),
            _ => false
        };
        if (!valid) throw new AppException("rule_target_invalid", "Ціль правила — рівно один активний курс або програма.");
        var kind = b.Kind ?? AssignmentKinds.Mandatory;
        if (kind is not (AssignmentKinds.Mandatory or AssignmentKinds.Recommended)) throw new AppException("rule_target_invalid", "Вид призначення: обов'язкове чи рекомендоване.");
        if (b.DueDays is < 1 or > 730) throw new AppException("due_days_invalid", "Строк у днях — від 1 до 730.");
        var departments = (b.DepartmentIds ?? []).Distinct().ToArray();
        var positions = (b.PositionIds ?? []).Distinct().ToArray();
        if (departments.Length > AssignmentRule.MaxFilterItems || positions.Length > AssignmentRule.MaxFilterItems)
            throw new AppException("rule_filter_invalid", $"Фільтр — не більше {AssignmentRule.MaxFilterItems} підрозділів і посад.");
        if (departments.Length == 0 && !scope.Unrestricted)
            throw new AppException("rule_filter_invalid", "Правило для всіх підрозділів створює лише адміністратор з областю «все»: оберіть підрозділи.");
        foreach (var d in departments)
            if (!scope.Allows(d) || !await org.DepartmentExists(d, ct)) throw LearningAccess.DepartmentNotFound();
        return (trigger, target, kind, departments, positions);
    }

    public async Task<LearningRuleApplicationPageDto> Applications(Guid id, string? outcome, string? cursor, CancellationToken ct)
    {
        var rule = await Load(id, await access.Rules(ct), ct, tracking: false);
        var q = db.RuleApplications.AsNoTracking().Where(a => a.RuleId == rule.Id);
        if (!string.IsNullOrEmpty(outcome)) q = q.Where(a => a.Outcome == outcome);
        if (cursors.Unprotect<EventCursor>(cursor) is { } c) q = q.Where(a => a.At < c.At || (a.At == c.At && a.TriggerEventId.CompareTo(c.Id) < 0));
        const int take = 50;
        var rows = await q.OrderByDescending(a => a.At).ThenByDescending(a => a.TriggerEventId).Take(take + 1)
            .Join(db.TriggerEvents, a => a.TriggerEventId, e => e.Id, (a, e) => new { a, e.Trigger, e.PersonId, e.OccurredOn }).ToListAsync(ct);
        var page = rows.Take(take).ToList();
        var cards = await people.Cards(page.Select(r => r.PersonId), ct);
        var items = page.Select(r => new LearningRuleApplicationDto(r.a.TriggerEventId, r.Trigger, new LearningRefDto(r.PersonId, cards.TryGetValue(r.PersonId, out var c) ? c.FullName : null),
            r.OccurredOn, r.a.Outcome, r.a.AssignmentId, r.a.ProgramEnrolmentId, r.a.At)).ToList();
        var last = page.LastOrDefault();
        return new LearningRuleApplicationPageDto(items, rows.Count > take && last is not null ? cursors.Protect(new EventCursor(last.a.At, last.a.TriggerEventId)) : null);
    }

    // ---- Проходи (область «все») ----

    public async Task<LearningTriggerRunPageDto> Runs(string? status, string? cursor, CancellationToken ct)
    {
        await access.EnsureRulesAll(ct);
        var q = db.TriggerRuns.AsNoTracking();
        if (!string.IsNullOrEmpty(status)) q = q.Where(r => r.Status == status);
        if (cursors.Unprotect<IdCursor>(cursor) is { } c) q = q.Where(r => r.Id.CompareTo(c.Id) < 0);
        const int take = 50;
        var rows = await q.OrderByDescending(r => r.Id).Take(take + 1).Select(r => new { r, V = EF.Property<uint>(r, "xmin") }).ToListAsync(ct);
        var page = rows.Take(take).ToList();
        var active = await ActiveGuardedRules(ct);
        var failed = page.Where(x => x.r.Status == TriggerRunStatuses.Failed).Select(x => x.r.Id).ToList();
        var guarded = LearningTriggers.Guarded.ToList();
        var pending = failed.Count == 0 ? []
            : (await db.TriggerEvents.AsNoTracking().Where(e => failed.Contains(e.RunId) && e.ProcessedAt == null && guarded.Contains(e.Trigger))
                .Select(e => e.RunId).Distinct().ToListAsync(ct)).ToHashSet();
        return new LearningTriggerRunPageDto(page.Select(x => RunDto(x.r, x.V, active, pending.Contains(x.r.Id))).ToList(),
            rows.Count > take ? cursors.Protect(new IdCursor(page[^1].r.Id)) : null);
    }

    private Task<bool> PendingGuarded(Guid runId, CancellationToken ct)
    {
        var guarded = LearningTriggers.Guarded.ToList();
        return db.TriggerEvents.AsNoTracking().AnyAsync(e => e.RunId == runId && e.ProcessedAt == null && guarded.Contains(e.Trigger), ct);
    }

    private Task<int> ActiveGuardedRules(CancellationToken ct) =>
        db.Rules.AsNoTracking().CountAsync(r => r.Status == RuleStatuses.Active && (r.Trigger == LearningTriggers.Transfer || r.Trigger == LearningTriggers.Manager), ct);

    private static LearningTriggerRunDto RunDto(TriggerRun r, uint version, int activeRules, bool pendingGuarded) =>
        new(r.Id, r.Reason, r.StartedAt, r.FinishedAt, r.Status, r.Hires, r.Transfers, r.Managers, activeRules, r.DecidedAt, version,
            TriggerGuard.AwaitsDecision(r.Status, pendingGuarded));

    public async Task<LearningTriggerEventPageDto> Events(Guid runId, string? trigger, string? cursor, CancellationToken ct)
    {
        await access.EnsureRulesAll(ct);
        if (!await db.TriggerRuns.AnyAsync(r => r.Id == runId, ct)) throw LearningAccess.RunNotFound();
        var q = db.TriggerEvents.AsNoTracking().Where(e => e.RunId == runId);
        if (!string.IsNullOrEmpty(trigger)) q = q.Where(e => e.Trigger == trigger);
        if (cursors.Unprotect<IdCursor>(cursor) is { } c) q = q.Where(e => e.Id.CompareTo(c.Id) > 0);
        const int take = 50;
        var rows = await q.OrderBy(e => e.Id).Take(take + 1).ToListAsync(ct);
        var page = rows.Take(take).ToList();
        var cards = await people.Cards(page.Select(e => e.PersonId), ct);
        var depts = await facts.GetDepartmentNames(page.Select(e => e.DepartmentId).Distinct().ToList(), ct);
        var positions = await facts.GetPositionNames(
            page.Select(e => e.PositionId).Concat(page.Where(e => e.PrevPositionId != null).Select(e => e.PrevPositionId!.Value)).Distinct().ToList(), ct);
        var items = page.Select(e => new LearningTriggerEventDto(e.Id, e.Trigger, new LearningRefDto(e.PersonId, cards.TryGetValue(e.PersonId, out var card) ? card.FullName : null),
            new LearningRefDto(e.DepartmentId, depts.GetValueOrDefault(e.DepartmentId)), new LearningRefDto(e.PositionId, positions.GetValueOrDefault(e.PositionId)),
            e.PrevPositionId is { } prev ? new LearningRefDto(prev, positions.GetValueOrDefault(prev)) : null, e.OccurredOn, e.DetectedAt, e.ProcessedAt)).ToList();
        return new LearningTriggerEventPageDto(items, rows.Count > take ? cursors.Protect(new IdCursor(page[^1].Id)) : null);
    }

    /// <summary>
    /// Рішення щодо утриманого проходу (або невдалого з необробленими <c>transfer</c>/<c>manager</c> — як утриманого): <c>confirm</c> — події
    /// <c>transfer</c>/<c>manager</c> застосує <c>development-sync</c> (з повторною перевіркою); <c>discard</c> — цим подіям ставиться <c>processed_at</c> без
    /// застосувань. Повторне рішення — 409 <c>trigger_run_decided</c>.
    /// </summary>
    public async Task<LearningTriggerRunDto> Decide(Guid id, bool confirm, LearningVersionBody? body, CancellationToken ct)
    {
        await access.EnsureRulesAll(ct);
        var run = await db.TriggerRuns.FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw LearningAccess.RunNotFound();
        if (body?.Version is { } v) db.Entry(run).Property<uint>("xmin").OriginalValue = v;
        var now = time.GetUtcNow();
        run.Decide(confirm, access.Me, now, run.Status == TriggerRunStatuses.Failed && await PendingGuarded(id, ct));
        db.Touch(run);
        if (!confirm)
        {
            var guarded = LearningTriggers.Guarded.ToList();
            foreach (var e in await db.TriggerEvents.Where(e => e.RunId == id && e.ProcessedAt == null && guarded.Contains(e.Trigger)).ToListAsync(ct))
                e.Processed(now);
        }
        await db.SaveChangesAsync(ct);
        var version = await db.TriggerRuns.AsNoTracking().Where(r => r.Id == id).Select(r => EF.Property<uint>(r, "xmin")).FirstAsync(ct);
        return RunDto(run, version, await ActiveGuardedRules(ct), false);
    }
}
