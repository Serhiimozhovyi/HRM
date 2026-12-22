using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Development.Application;

/// <summary>
/// Пропозиція навчання: <c>Trigger</c> — <c>reserve</c> (людину внесено до резерву) або <c>mentor</c> (людина стала наставником наступника); <c>Person</c> — кому
/// призначити.
/// </summary>
public sealed record ReserveProposalDto(
    Guid RuleId, Guid NominationId, string Trigger, ReservePersonDto Person, string RuleTitle, string Target, string TargetTitle, string Kind, int? DueDays,
    string KeyPositionName, string KeyPositionDepartmentName, DateTimeOffset Since);

public sealed record ReserveProposalListDto(IReadOnlyList<ReserveProposalDto> Items, int Total);

public sealed record ReserveProposalBody(Guid RuleId, Guid NominationId, Guid PersonId);

public sealed record ReserveProposalDecisionDto(string Decision);

/// <summary>
/// Пропозиції навчання за правилами <c>reserve</c> і <c>mentor</c> (БВ-4). Автоматично тут нічого не призначається: курс у «Моєму навчанні» розкрив би номінацію.
/// Пропозиції обчислюються щоразу з активних правил і номінацій, зберігається лише рішення. Бачить їх той, хто веде резерв цієї посади й має право призначати навчання
/// цій людині; про себе ніхто не бачить. Подій тригерів і рядків <c>rule_application</c> немає: журнал правила читають без права на резерв.
/// </summary>
internal sealed class ReserveProposals(
    DevelopmentDbContext db, LearningAccess access, ReserveViewers viewers, LearningPeople people, LearningAssignments assignments, LearningPrograms programs,
    IOrgDirectory org, IEmploymentFacts facts, IAccessLog accessLog, IFeatureToggles toggles, TimeProvider time)
{
    private const int MaxItems = 200;

    internal sealed record Proposal(AssignmentRule Rule, Nomination Nomination, KeyPosition Key, Guid PersonId, string TargetTitle, DateTimeOffset Since);

    /// <summary>Усі тогли, без яких пропозицій немає (вхідні дії йдуть повз ендпоінти).</summary>
    public async Task<bool> Enabled(CancellationToken ct) =>
        await toggles.IsEnabled(DevelopmentFeatureKeys.ReserveProposals, ct) && await toggles.IsEnabled(DevelopmentFeatureKeys.Reserve, ct)
                                                                             && await toggles.IsEnabled(DevelopmentFeatureKeys.Rules, ct);

    public async Task<ReserveProposalListDto> List(CancellationToken ct)
    {
        // Та сама людина за тим самим правилом (номінації на кілька посад) — один рядок: рішення діє на всі.
        var all = Distinct(await Pending(ct));
        var page = all.OrderBy(p => p.Since).ThenBy(p => p.Nomination.Id).ThenBy(p => p.Rule.Id).Take(MaxItems).ToList();
        if (page.Count == 0) return new ReserveProposalListDto([], 0);
        // Журнал доступу до відповіді (fail-closed): збій — 503 без даних.
        await accessLog.RecordMany(LearningReserve.EntityType, page.Select(p => p.Nomination.Id).Distinct().ToList(), AccessActions.ReserveList, $"proposals;count={page.Count}", ct);
        var cards = await people.Cards(page.Select(p => p.PersonId).Distinct().ToList(), ct);
        var depts = await facts.GetDepartmentNames(page.Select(p => p.Key.DepartmentId).Distinct().ToList(), ct);
        var positions = await facts.GetPositionNames(page.Select(p => p.Key.PositionId).Distinct().ToList(), ct);
        var items = page.Select(p => new ReserveProposalDto(p.Rule.Id, p.Nomination.Id, p.Rule.Trigger,
            cards.TryGetValue(p.PersonId, out var c) ? new ReservePersonDto(p.PersonId, c.FullName, c.PositionName, c.DepartmentName) : new ReservePersonDto(p.PersonId, "—", null, null),
            p.Rule.Title, p.Rule.Target, p.TargetTitle, p.Rule.Kind, p.Rule.DueDays, positions.GetValueOrDefault(p.Key.PositionId) ?? "",
            depts.GetValueOrDefault(p.Key.DepartmentId) ?? "", p.Since)).ToList();
        return new ReserveProposalListDto(items, all.Count);
    }

    /// <summary>Кількість для вхідної дії: без імен і без рядка журналу доступу.</summary>
    public async Task<int> Count(CancellationToken ct) => Distinct(await Pending(ct)).Count;

    /// <summary>
    /// Рішення. <c>accepted</c> — звичайне ручне призначення чи запис на програму від імені координатора, без посилання на правило чи резерв; призначення й рішення
    /// зберігаються разом.
    /// </summary>
    public async Task<ReserveProposalDecisionDto> Decide(ReserveProposalBody b, string decision, CancellationToken ct)
    {
        var v = await viewers.Current(ct);
        var n = await db.Nominations.AsNoTracking().FirstOrDefaultAsync(x => x.Id == b.NominationId, ct) ?? throw LearningAccess.NominationNotFound();
        var key = await db.KeyPositions.AsNoTracking().FirstAsync(k => k.Id == n.KeyPositionId, ct);
        if (ReserveVisibility.Nomination(v, key.Id, key.DepartmentId, n.PersonId, n.DepartmentId) != ReserveAccessLevel.Manage) throw LearningAccess.NominationNotFound();
        var same = (await Pending(ct)).Where(p => p.Rule.Id == b.RuleId && p.PersonId == b.PersonId).ToList();
        if (same.FirstOrDefault(p => p.Nomination.Id == n.Id) is not { } proposal) throw Stale();

        await accessLog.Record(LearningReserve.EntityType, n.Id, AccessActions.ReserveView, ct);
        var now = time.GetUtcNow();
        foreach (var p in same) db.ReserveProposalDecisions.Add(new ReserveProposalDecision(p.Rule.Id, p.Nomination.Id, p.PersonId, decision, access.Me, now));
        try
        {
            if (decision == ReserveProposalDecisions.Dismissed) await db.SaveChangesAsync(ct);
            else if (proposal.Rule.Target == RuleTargets.Course)
            {
                var r = await assignments.Assign(new LearningAssignBody(proposal.Rule.CourseId!.Value, b.PersonId, proposal.Rule.Kind, null, proposal.Rule.DueDays, null), ct);
                if (r.Assignment is null) throw Stale();
            }
            else await programs.Enrol(proposal.Rule.ProgramId!.Value, new LearningProgramEnrolBody([b.PersonId], null), ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            throw Stale();
        }
        return new ReserveProposalDecisionDto(decision);
    }

    private static AppException Stale() => new("proposal_decided", "Цю пропозицію вже опрацьовано або вона більше не потрібна. Оновіть список.", 409);

    private static List<Proposal> Distinct(IEnumerable<Proposal> items) =>
        items.GroupBy(p => (p.Rule.Id, p.PersonId)).Select(g => g.OrderBy(p => p.Since).ThenBy(p => p.Nomination.Id).First()).ToList();

    private async Task<List<Proposal>> Pending(CancellationToken ct)
    {
        var v = await viewers.Current(ct);
        if (!v.CanManage || !access.Has(DevelopmentPermissionCodes.AssignmentManage)) return [];
        var triggers = LearningTriggers.Proposed.ToList();
        var rules = await db.Rules.AsNoTracking().Where(r => r.Status == RuleStatuses.Active && triggers.Contains(r.Trigger) && r.ActivatedAt != null).ToListAsync(ct);
        if (rules.Count == 0) return [];

        var q = db.Nominations.AsNoTracking().Where(n => n.Status == NominationStatuses.Active)
            .Join(db.KeyPositions.AsNoTracking().Where(k => k.Status == KeyPositionStatuses.Active), n => n.KeyPositionId, k => k.Id, (n, k) => new { n, k });
        if (!v.Manage!.Unrestricted)
        {
            var allowed = v.Manage.DepartmentIds.ToList();
            q = q.Where(x => allowed.Contains(x.k.DepartmentId));
        }
        var rows = (await q.ToListAsync(ct))
            .Where(x => ReserveVisibility.Nomination(v, x.k.Id, x.k.DepartmentId, x.n.PersonId, x.n.DepartmentId) == ReserveAccessLevel.Manage).ToList();

        // Правило діє лише вперед (ADR-0023, п. 4). Про себе (і як про наставника) пропозиції не бачить ніхто.
        var found = new List<Proposal>();
        foreach (var rule in rules)
            foreach (var x in rows)
                if (ReserveProposalRules.Subject(rule.Trigger, x.n) is { } s && s.PersonId != v.EmployeeId && RuleLifecycle.AppliesTo(rule.Status, rule.ActivatedAt, s.Since))
                    found.Add(new Proposal(rule, x.n, x.k, s.PersonId, "", s.Since));
        if (found.Count == 0) return [];

        var persons = found.Select(p => p.PersonId).Distinct().ToList();
        var scope = await access.Manage(ct);
        var placements = await people.Placements(persons, ct);
        var held = new Dictionary<Guid, List<(Guid Position, Guid Department)>>();
        foreach (var chunk in persons.Chunk(500))
            foreach (var h in await facts.GetHeldPositions(chunk.ToList(), Kyiv.Today(time), false, ct))
            {
                if (!held.TryGetValue(h.PersonId, out var list)) held[h.PersonId] = list = [];
                list.Add((h.PositionId, h.DepartmentId));
            }
        var nominationIds = found.Select(p => p.Nomination.Id).Distinct().ToList();
        var decided = (await db.ReserveProposalDecisions.AsNoTracking().Where(d => nominationIds.Contains(d.NominationId)).Select(d => new { d.RuleId, d.NominationId, d.PersonId })
            .ToListAsync(ct)).Select(d => (d.RuleId, d.NominationId, d.PersonId)).ToHashSet();

        var courseIds = rules.Where(r => r.CourseId != null).Select(r => r.CourseId!.Value).Distinct().ToList();
        var programIds = rules.Where(r => r.ProgramId != null).Select(r => r.ProgramId!.Value).Distinct().ToList();
        var courseTitles = await db.Courses.AsNoTracking().Where(c => courseIds.Contains(c.Id) && c.Status == CourseStatuses.Active).ToDictionaryAsync(c => c.Id, c => c.Title, ct);
        var programTitles = await db.Programs.AsNoTracking().Where(p => programIds.Contains(p.Id) && p.Status == ProgramStatuses.Active).ToDictionaryAsync(p => p.Id, p => p.Title, ct);
        var courseStates = (await db.Assignments.AsNoTracking().Where(a => persons.Contains(a.PersonId) && courseIds.Contains(a.CourseId))
            .Select(a => new { a.PersonId, a.CourseId, a.Status }).ToListAsync(ct)).ToLookup(a => (a.PersonId, a.CourseId), a => a.Status);
        var completions = (await db.Completions.AsNoTracking().Where(c => persons.Contains(c.PersonId) && courseIds.Contains(c.CourseId))
            .Select(c => new { c.PersonId, c.CourseId }).ToListAsync(ct)).Select(c => (c.PersonId, c.CourseId)).ToHashSet();
        var programStates = (await db.Enrolments.AsNoTracking().Where(e => persons.Contains(e.PersonId) && programIds.Contains(e.ProgramId))
            .Select(e => new { e.PersonId, e.ProgramId, e.Status }).ToListAsync(ct)).ToLookup(e => (e.PersonId, e.ProgramId), e => e.Status);

        var tree = new SubtreeCache();
        var result = new List<Proposal>();
        foreach (var p in found)
        {
            var rule = p.Rule;
            if (decided.Contains((rule.Id, p.Nomination.Id, p.PersonId))) continue;
            if (placements.GetValueOrDefault(p.PersonId) is not { Active: true, DepartmentId: { } dept } || !scope.Allows(dept)) continue;
            string? title;
            if (rule.CourseId is { } course)
            {
                title = courseTitles.GetValueOrDefault(course);
                var states = courseStates[(p.PersonId, course)].ToList();
                if (states.Any(s => s is AssignmentStatuses.Assigned or AssignmentStatuses.InProgress)) continue;
                if (rule.SkipIfCompleted && (states.Contains(AssignmentStatuses.Completed) || completions.Contains((p.PersonId, course)))) continue;
            }
            else
            {
                title = programTitles.GetValueOrDefault(rule.ProgramId!.Value);
                var states = programStates[(p.PersonId, rule.ProgramId!.Value)].ToList();
                if (states.Contains(EnrolmentStatuses.Active) || (rule.SkipIfCompleted && states.Contains(EnrolmentStatuses.Completed))) continue;
            }
            if (title is null) continue;
            var fits = false;
            foreach (var h in held.GetValueOrDefault(p.PersonId) ?? [])
                if ((rule.PositionIds.Length == 0 || rule.PositionIds.Contains(h.Position))
                    && (rule.DepartmentIds.Length == 0 || await tree.Contains(org, rule.DepartmentIds, h.Department, ct))) { fits = true; break; }
            if (fits) result.Add(p with { TargetTitle = title });
        }
        return result;
    }
}
