using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Messaging;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Hrm.Platform.Work;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Development.Application;

public static class DevelopmentActionKinds
{
    /// <summary>Погоджений запит HR на навчання, який треба обробити (адміністратору навчання).</summary>
    public const string Request = "development.request";

    /// <summary>Збій запису в LMS, незавершена передача запиту HR чи знімок каталогу, що чекає підтвердження.</summary>
    public const string LmsAttention = "development.lms-attention";

    /// <summary>Прохід виявлення тригерів утримано запобіжником: чекає рішення адміністратора з областю «все» (одна дія на прохід).</summary>
    public const string RulesRunHeld = "development.rules-run-held";

    /// <summary>Перегляд готовності наступників ключової посади наближається (одна дія на ключову посаду; заголовок — посада й підрозділ, без ПІБ).</summary>
    public const string ReserveReview = "development.reserve-review";

    /// <summary>Навчання для резерву й наставників чекає рішення координатора (одна дія на всіх; лише кількість, без ПІБ і посад).</summary>
    public const string ReserveProposal = "development.reserve-proposal";

    /// <summary>Перегляд ІПР наближається (власнику плану, а плану без власника з доступом — тримачам області; заголовок — лише підрозділ, без ПІБ і назви плану).</summary>
    public const string IdpReview = "development.idp-review";

    /// <summary>Незаповнені анкети оцінювання (одна дія на сесію; без ПІБ).</summary>
    public const string Assessment = "development.assessment";

    /// <summary>Сесію завершено, але не всім написано висновок і відкрито результат (автору сесії; без ПІБ).</summary>
    public const string AssessmentRelease = "development.assessment-release";

    /// <summary>Відповідальному за захід: учасників без облікового запису треба попередити особисто (Q-296; список — у картці заходу, у заголовку лише кількість).</summary>
    public const string EventNotify = "development.event-notify";
    public const string EventFact = "development.event-fact";
}

/// <summary>Вхідні дії Development: запити на навчання й увага до LMS. Без ПІБ, назв курсів і оцінок.</summary>
internal sealed class DevelopmentActionSource(
    DevelopmentDbContext db, LearningAccess access, ReserveViewers viewers, ICurrentUser user, IFeatureToggles toggles, ISettings settings, IEmploymentFacts facts,
    IAccessDirectory directory, LearningPeople people, TrainingEvents events, ReserveProposals proposals, TimeProvider time, Microsoft.Extensions.Logging.ILogger<DevelopmentActionSource> logger)
    : IPendingActionSource
{
    public string Module => "Development";

    /// <summary>Строк рішення щодо утриманого чи невдалого проходу: дні від початку проходу (власна константа, не строк запитів HR).</summary>
    public const int HeldRunDueDays = 3;

    public async Task<PendingActionPage> ForCurrentUser(int max, CancellationToken ct)
    {
        if (user.UserId is null || max <= 0 || !await toggles.IsEnabled(DevelopmentFeatureKeys.Module, ct)) return PendingActionPage.Empty;
        var today = Kyiv.Today(time);
        var parts = new List<(IEnumerable<PendingAction> Items, int Total, int Overdue)>();

        if (user.Has(DevelopmentPermissionCodes.RequestHandle) && await toggles.IsEnabled(DevelopmentFeatureKeys.HrRequests, ct))
        {
            var scope = await access.Requests(ct);
            var q = db.Requests.AsNoTracking().Where(r => r.Status == LearningRequestStatuses.New);
            if (!scope.Unrestricted)
            {
                var ids = scope.DepartmentIds.ToList();
                q = q.Where(r => ids.Contains(r.DepartmentId));
            }
            var days = await settings.Get(DevelopmentSettings.RequestDays, DevelopmentSettings.DefaultRequestDays, ct);
            var cutoff = Kyiv.StartOf(today.AddDays(-days));
            var total = await q.CountAsync(ct);
            var overdue = await q.CountAsync(r => r.CreatedAt < cutoff, ct);
            var rows = await q.OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).Take(max).Select(r => new { r.Id, r.HrRequestNumber, r.DepartmentId, r.CreatedAt }).ToListAsync(ct);
            var names = await facts.GetDepartmentNames(rows.Select(r => r.DepartmentId).Distinct().ToList(), ct);
            var items = rows.Select(r =>
            {
                var due = Kyiv.DateOf(r.CreatedAt).AddDays(days);
                var dept = names.GetValueOrDefault(r.DepartmentId);
                return new PendingAction($"{DevelopmentActionKinds.Request}:{r.Id}", Module, DevelopmentActionKinds.Request, $"Запит на навчання {r.HrRequestNumber} · {dept}",
                    "Запит на навчання", dept, due, due < today, $"/development/requests/{r.Id}");
            }).ToList();
            parts.Add((items, total, overdue));
        }

        if (user.Has(DevelopmentPermissionCodes.LmsImport) && (await access.LmsScope(ct)).Unrestricted)
        {
            var items = new List<PendingAction>();
            var failed = await db.Assignments.AsNoTracking().CountAsync(a => a.LmsEnrolStatus == EnrolStatuses.Failed, ct);
            if (failed > 0)
                items.Add(new PendingAction($"{DevelopmentActionKinds.LmsAttention}:enrol", Module, DevelopmentActionKinds.LmsAttention,
                    $"LMS: не вдалося записати {failed} працівників", "LMS", null, null, false, "/development/lms"));
            var hr = await db.Requests.AsNoTracking().CountAsync(r => r.Status != LearningRequestStatuses.New && r.HrDoneAt == null && r.HrAttempts >= DevelopmentJobs.MaxHrAttempts, ct);
            if (hr > 0)
                items.Add(new PendingAction($"{DevelopmentActionKinds.LmsAttention}:hr", Module, DevelopmentActionKinds.LmsAttention,
                    "Запит HR не позначено виконаним", "LMS", null, null, false, "/development/lms"));
            var lastPull = await db.Exchanges.AsNoTracking().Where(e => e.Kind == ExchangeKinds.PullCourses && !e.DryRun).OrderByDescending(e => e.StartedAt).FirstOrDefaultAsync(ct);
            if (lastPull is { Status: ExchangeStatuses.Refused })
                items.Add(new PendingAction($"{DevelopmentActionKinds.LmsAttention}:pull", Module, DevelopmentActionKinds.LmsAttention,
                    "LMS: знімок каталогу чекає підтвердження архівування", "LMS", null, null, false, "/development/lms"));
            if (items.Count > 0) parts.Add((items.Take(max).ToList(), items.Count, 0));
        }
        if (user.Has(DevelopmentPermissionCodes.RuleManage) && await toggles.IsEnabled(DevelopmentFeatureKeys.Rules, ct) && (await access.Rules(ct)).Unrestricted)
        {
            // Утриманий запобіжником або невдалий прохід, що встиг записати необроблені transfer/manager (обробляється як утриманий).
            var guarded = LearningTriggers.Guarded.ToList();
            var q = db.TriggerRuns.AsNoTracking().Where(r => r.Status == TriggerRunStatuses.Held
                                                             || (r.Status == TriggerRunStatuses.Failed
                                                                 && db.TriggerEvents.Any(e => e.RunId == r.Id && e.ProcessedAt == null && guarded.Contains(e.Trigger))));
            var total = await q.CountAsync(ct);
            if (total > 0)
            {
                var rows = await q.OrderBy(r => r.StartedAt).ThenBy(r => r.Id).Take(max).Select(r => new { r.Id, r.StartedAt, r.Status, r.Transfers, r.Managers }).ToListAsync(ct);
                var items = rows.Select(r =>
                {
                    var due = Kyiv.DateOf(r.StartedAt).AddDays(HeldRunDueDays);
                    var title = r.Status == TriggerRunStatuses.Failed
                        ? $"Автопризначення: прохід завершився помилкою, {r.Transfers} переведень і {r.Managers} керівників чекають підтвердження"
                        : $"Автопризначення: {r.Transfers} переведень і {r.Managers} керівників чекають підтвердження";
                    return new PendingAction($"{DevelopmentActionKinds.RulesRunHeld}:{r.Id}", Module, DevelopmentActionKinds.RulesRunHeld, title, "Автопризначення", null, due,
                        due < today, $"/development/trigger-runs/{r.Id}");
                }).ToList();
                parts.Add((items, total, items.Count(i => i.Overdue)));
            }
        }
        if (user.Has(DevelopmentPermissionCodes.ReserveManage) && await toggles.IsEnabled(DevelopmentFeatureKeys.Reserve, ct))
        {
            var part = await ReserveReviews(today, max, ct);
            if (part.Total > 0) parts.Add(part);
            if (await proposals.Enabled(ct) && await proposals.Count(ct) is > 0 and var waiting)
                parts.Add(([new PendingAction($"{DevelopmentActionKinds.ReserveProposal}:pending", Module, DevelopmentActionKinds.ReserveProposal,
                    $"Кадровий резерв: пропозицій навчання чекають рішення: {waiting}", "Кадровий резерв", null, null, false, "/development/reserve?tab=proposals")], 1, 0));
        }
        if (user.Has(DevelopmentPermissionCodes.IdpManage) && await toggles.IsEnabled(DevelopmentFeatureKeys.Idp, ct))
        {
            var part = await IdpReviews(today, max, ct);
            if (part.Total > 0) parts.Add(part);
        }
        if (await toggles.IsEnabled(DevelopmentFeatureKeys.Assessment, ct))
        {
            var part = await Assessments(today, max, ct);
            if (part.Total > 0) parts.Add(part);
        }
        if (await toggles.IsEnabled(DevelopmentFeatureKeys.Events, ct))
        {
            var part = await EventNotices(today, max, ct);
            if (part.Total > 0) parts.Add(part);
            var factsDue = await EventFacts(today, max, ct);
            if (factsDue.Total > 0) parts.Add(factsDue);
        }
        return parts.Count == 0 ? PendingActionPage.Empty : PendingActionOrder.Merge(parts, max);
    }

    /// <summary>Оцінка 360: кожному — незаповнені анкети активних сесій; автору завершеної сесії — люди області, яким ще не відкрито результат.</summary>
    private async Task<(IEnumerable<PendingAction> Items, int Total, int Overdue)> Assessments(DateOnly today, int max, CancellationToken ct)
    {
        var items = new List<PendingAction>();
        if (access.Employee is { } me)
        {
            var mine = await db.AssessmentRaters.AsNoTracking().Where(r => r.PersonId == me && r.Status == AssessmentRaterStatuses.Invited)
                .Join(db.AssessmentSubjects, r => r.SubjectId, x => x.Id, (r, x) => x.SessionId)
                .Join(db.AssessmentSessions.Where(s => s.Status == AssessmentSessionStatuses.Active), id => id, s => s.Id, (_, s) => new { s.Id, s.EndsOn })
                .GroupBy(s => new { s.Id, s.EndsOn }).Select(g => new { g.Key.Id, g.Key.EndsOn, Count = g.Count() }).ToListAsync(ct);
            items.AddRange(mine.Select(s => new PendingAction($"{DevelopmentActionKinds.Assessment}:{s.Id}", Module, DevelopmentActionKinds.Assessment,
                $"Заповніть анкети оцінювання: {s.Count}", "Оцінка 360", null, s.EndsOn, s.EndsOn < today, "/me/assessments")));
        }
        if (user.Has(DevelopmentPermissionCodes.AssessmentManage))
        {
            var userId = user.UserId!.Value;
            var selves = (await access.Selves(ct)).ToList();
            var scope = await access.AssessmentManage(ct);
            var ids = scope.DepartmentIds.ToList();
            var all = scope.Unrestricted;
            var waiting = await db.AssessmentSubjects.AsNoTracking().Where(x => x.ReleasedAt == null && !selves.Contains(x.PersonId) && (all || ids.Contains(x.DepartmentId)))
                .Join(db.AssessmentSessions.Where(s => s.Status == AssessmentSessionStatuses.Closed && s.OwnerUserId == userId), x => x.SessionId, s => s.Id, (_, s) => new { s.Id })
                .GroupBy(s => s.Id).Select(g => new { Id = g.Key, Count = g.Count() }).ToListAsync(ct);
            items.AddRange(waiting.Select(s => new PendingAction($"{DevelopmentActionKinds.AssessmentRelease}:{s.Id}", Module, DevelopmentActionKinds.AssessmentRelease,
                $"Результати оцінювання чекають висновку: {s.Count}", "Оцінка 360", null, null, false, $"/development/assessments/{s.Id}")));
        }
        return (PendingActionOrder.Sort(items).Take(max).ToList(), items.Count, items.Count(i => i.Overdue));
    }

    /// <summary>
    /// Захід закінчився понад <c>development.events.fact-due-hours</c> тому, а факту немає: дія відповідального. Якщо сповістити його нікуди (немає активного
    /// облікового запису) — адміністраторам навчання, які керують цим заходом, щоб захід не загубився.
    /// </summary>
    private async Task<(IEnumerable<PendingAction> Items, int Total, int Overdue)> EventFacts(DateOnly today, int max, CancellationToken ct)
    {
        var hours = await settings.Get(TrainingFacts.FactDueHours, TrainingFacts.DefaultFactDueHours, ct);
        var before = time.GetUtcNow().AddHours(-hours);
        var userId = user.UserId!.Value;
        var person = user.EmployeeId;
        var q = db.TrainingEvents.AsNoTracking().Where(e => (e.Status == TrainingEventStatuses.Planned || e.Status == TrainingEventStatuses.InProgress) && e.EndsAt <= before);
        var rows = await q.Where(e => e.ResponsibleUserId == userId || (person != null && e.ResponsiblePersonId == person)).ToListAsync(ct);
        if (user.Has(DevelopmentPermissionCodes.EventsManage))
        {
            var rights = await events.FactRights(ct);
            var mine = rows.Select(r => r.Id).ToHashSet();
            var others = (await q.ToListAsync(ct)).Where(e => !mine.Contains(e.Id)).ToList();
            var ids = others.Select(e => e.Id).ToList();
            var departments = (await db.TrainingParticipants.AsNoTracking().Where(p => ids.Contains(p.EventId)).Select(p => new { p.EventId, p.DepartmentId }).Distinct().ToListAsync(ct))
                .ToLookup(p => p.EventId, p => p.DepartmentId);
            others = others.Where(e => rights.AsAdmin(e, departments[e.Id].ToList())).ToList();
            var (users, _) = others.Count == 0 ? ([], []) : await people.Reach(others.Select(e => e.ResponsiblePersonId).Distinct().ToList(), ct);
            rows.AddRange(others.Where(e => !users.ContainsKey(e.ResponsiblePersonId)));
        }
        if (rows.Count == 0) return ([], 0, 0);
        var courseIds = rows.Select(r => r.CourseId).Distinct().ToList();
        var titles = await db.Courses.AsNoTracking().Where(c => courseIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Title, ct);
        var items = rows.OrderBy(r => r.EndsAt).ThenBy(r => r.Id).Select(r =>
        {
            var due = Kyiv.DateOf(r.EndsAt.AddHours(hours));
            return new PendingAction($"{DevelopmentActionKinds.EventFact}:{r.Id}", Module, DevelopmentActionKinds.EventFact,
                $"Внести факт заходу: {titles.GetValueOrDefault(r.CourseId)} · {Kyiv.DateOf(r.StartsAt):dd.MM.yyyy}", "Обов'язкове навчання", null, due, due < today, $"/development/events/{r.Id}/fact");
        }).ToList();
        return (items.Take(max), items.Count, items.Count(i => i.Overdue));
    }

    /// <summary>
    /// Заходи, за які відповідає користувач і в яких нагадування (або повідомлення про перенесення чи скасування) не дійшло людям без облікового запису:
    /// одна дія на захід до його початку. Дозволу навчання не потрібно — лише бути відповідальним.
    /// </summary>
    private async Task<(IEnumerable<PendingAction> Items, int Total, int Overdue)> EventNotices(DateOnly today, int max, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var userId = user.UserId!.Value;
        var person = user.EmployeeId;
        var rows = await db.TrainingEvents.AsNoTracking()
            .Where(e => (e.ResponsibleUserId == userId || (person != null && e.ResponsiblePersonId == person)) && e.StartsAt > now && (e.Status == TrainingEventStatuses.Planned || e.Status == TrainingEventStatuses.Cancelled))
            .Select(e => new
            {
                e.Id, e.StartsAt, e.Status, e.CourseId,
                People = db.EventReminders.Where(r => r.EventId == e.Id && r.Version == e.RescheduleCount && r.Status == ReminderStatuses.SkippedNoUser && r.PersonId != e.ResponsiblePersonId
                                                      && (e.Status == TrainingEventStatuses.Planned || r.Step == EventReminderSteps.Cancelled)
                                                      && db.TrainingParticipants.Any(p => p.EventId == e.Id && p.PersonId == r.PersonId))
                    .Select(r => r.PersonId).Distinct().Count()
            })
            .Where(x => x.People > 0).OrderBy(x => x.StartsAt).ThenBy(x => x.Id).ToListAsync(ct);
        if (rows.Count == 0) return ([], 0, 0);
        var courseIds = rows.Select(r => r.CourseId).Distinct().ToList();
        var titles = await db.Courses.AsNoTracking().Where(c => courseIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Title, ct);
        var items = rows.Take(max).Select(r =>
        {
            var due = Kyiv.DateOf(r.StartsAt);
            var course = titles.GetValueOrDefault(r.CourseId);
            var title = r.Status == TrainingEventStatuses.Cancelled
                ? $"Попередити про скасування: {course} · без облікового запису — {r.People}"
                : $"Попередити про захід: {course} · без облікового запису — {r.People}";
            return new PendingAction($"{DevelopmentActionKinds.EventNotify}:{r.Id}", Module, DevelopmentActionKinds.EventNotify, title, "Обов'язкове навчання", null, due, due < today,
                $"/development/my-events/{r.Id}");
        }).ToList();
        return (items, rows.Count, 0);
    }

    /// <summary>
    /// Перегляд ІПР: активні плани в області <c>development.idp.manage</c>, не власний план; без зв'язку з особою — уся область, крім осіб із тим самим підтвердженим email (рішення 2026-12-14, Q-311). Дія — власнику; план «без
    /// власника» (власник утратив <c>development.idp.manage</c> в області плану чи сам є працівником плану) — усім тримачам області, як і нагадування власнику
    /// тоді не надсилається. Дія з'являється за <c>development.idp.review-notice-days</c> (7) днів до <c>next_review_on</c>.
    /// </summary>
    private async Task<(IEnumerable<PendingAction> Items, int Total, int Overdue)> IdpReviews(DateOnly today, int max, CancellationToken ct)
    {
        var selves = (await access.Selves(ct)).ToList();
        var scope = await access.Idp(ct);
        var notice = await DevelopmentSettings.Bounded(settings, DevelopmentSettings.IdpReviewNoticeDays, DevelopmentSettings.DefaultIdpReviewNoticeDays, 0, 90, logger, ct);
        var edge = today.AddDays(notice);
        var userId = user.UserId!.Value;
        var q = db.Idps.AsNoTracking().Where(p => p.Status == IdpStatuses.Active && !selves.Contains(p.PersonId) && p.NextReviewOn != null && p.NextReviewOn <= edge);
        if (!scope.Unrestricted)
        {
            var ids = scope.DepartmentIds.ToList();
            q = q.Where(p => ids.Contains(p.DepartmentId));
        }
        var due = await q.Select(p => new { p.Id, p.PersonId, p.DepartmentId, p.NextReviewOn, p.OwnerUserId }).ToListAsync(ct);
        if (due.Count == 0) return ([], 0, 0);
        var foreign = due.Where(p => p.OwnerUserId != userId).ToList();
        var orphaned = new HashSet<Guid>();
        if (foreign.Count > 0)
        {
            var holders = await directory.FindUsersByPermission(DevelopmentPermissionCodes.IdpManage, foreign.Select(p => p.DepartmentId).Distinct().ToList(), ct);
            var personUsers = await directory.FindUsersByEmployees(foreign.Select(p => p.PersonId).Distinct().ToList(), ct);
            foreach (var p in foreign)
            {
                var ownerIsEmployee = personUsers.TryGetValue(p.PersonId, out var u) && u == p.OwnerUserId;
                var ownerHasAccess = holders.TryGetValue(p.DepartmentId, out var list) && list.Any(x => x.UserId == p.OwnerUserId);
                if (ownerIsEmployee || !ownerHasAccess) orphaned.Add(p.Id);
            }
        }
        var mine = due.Where(p => p.OwnerUserId == userId || orphaned.Contains(p.Id)).ToList();
        if (mine.Count == 0) return ([], 0, 0);
        var rows = mine.OrderBy(p => p.NextReviewOn).ThenBy(p => p.Id).Take(max).ToList();
        var depts = await facts.GetDepartmentNames(rows.Select(r => r.DepartmentId).Distinct().ToList(), ct);
        var items = rows.Select(r =>
        {
            var dept = depts.GetValueOrDefault(r.DepartmentId);
            return new PendingAction($"{DevelopmentActionKinds.IdpReview}:{r.Id}", Module, DevelopmentActionKinds.IdpReview, $"Перегляд ІПР · {dept}", "План розвитку", dept,
                r.NextReviewOn, r.NextReviewOn < today, $"/development/idps/{r.Id}");
        }).ToList();
        return (items, mine.Count, mine.Count(p => p.NextReviewOn < today));
    }

    /// <summary>
    /// Перегляд резерву: ключові посади області <c>reserve.manage</c>, крім тих, які обіймає сам користувач чи куди він сам номінований; строк — найближчий <c>next_review_on</c> активних
    /// номінацій, крім власної номінації користувача; дія з'являється за <c>development.reserve.review-notice-days</c> (14) днів до строку.
    /// </summary>
    private async Task<(IEnumerable<PendingAction> Items, int Total, int Overdue)> ReserveReviews(DateOnly today, int max, CancellationToken ct)
    {
        var v = await viewers.Current(ct);
        var scope = v.Manage!;
        var notice = await DevelopmentSettings.Bounded(settings, DevelopmentSettings.ReserveReviewNoticeDays, DevelopmentSettings.DefaultReserveReviewNoticeDays, 0, 90, logger, ct);
        var edge = today.AddDays(notice);
        var q = db.Nominations.AsNoTracking().Where(n => n.Status == NominationStatuses.Active)
            .Join(db.KeyPositions.Where(k => k.Status == KeyPositionStatuses.Active), n => n.KeyPositionId, k => k.Id, (n, k) => new { n.PersonId, n.NextReviewOn, k.Id, k.DepartmentId, k.PositionId });
        if (!scope.Unrestricted)
        {
            var ids = scope.DepartmentIds.ToList();
            q = q.Where(x => ids.Contains(x.DepartmentId));
        }
        if (v.EmployeeId is { } me) q = q.Where(x => x.PersonId != me);
        var hidden = v.HiddenKeyPositionIds.ToList();
        if (hidden.Count > 0) q = q.Where(x => !hidden.Contains(x.Id));
        var due = await q.GroupBy(x => new { x.Id, x.DepartmentId, x.PositionId }).Select(g => new { g.Key.Id, g.Key.DepartmentId, g.Key.PositionId, Due = g.Min(x => x.NextReviewOn) })
            .Where(x => x.Due <= edge).ToListAsync(ct);
        if (due.Count == 0) return ([], 0, 0);
        var rows = due.OrderBy(x => x.Due).ThenBy(x => x.Id).Take(max).ToList();
        var depts = await facts.GetDepartmentNames(rows.Select(r => r.DepartmentId).Distinct().ToList(), ct);
        var positions = await facts.GetPositionNames(rows.Select(r => r.PositionId).Distinct().ToList(), ct);
        var items = rows.Select(r =>
        {
            var dept = depts.GetValueOrDefault(r.DepartmentId);
            return new PendingAction($"{DevelopmentActionKinds.ReserveReview}:{r.Id}", Module, DevelopmentActionKinds.ReserveReview,
                $"Перегляд резерву: {positions.GetValueOrDefault(r.PositionId)} · {dept}", "Кадровий резерв", dept, r.Due, r.Due < today, $"/development/reserve/key-positions/{r.Id}");
        }).ToList();
        return (items, due.Count, due.Count(x => x.Due < today));
    }
}

/// <summary>Дані для листів: назва курсу, дедлайн, підрозділ; кількості для дайджесту. Без ПІБ.</summary>
internal sealed class LearningNoticeDirectory(
    DevelopmentDbContext db, IEmploymentFacts facts, IAccessDirectory access, LearningPeople people, IMessengerReach messenger, TimeProvider time) : ILearningNoticeDirectory
{
    public async Task<AssessmentInvitationNotice?> AssessmentInvitation(Guid sessionId, Guid userId, CancellationToken ct = default)
    {
        var s = await db.AssessmentSessions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == sessionId && x.Status == AssessmentSessionStatuses.Active, ct);
        if (s is null) return null;
        var persons = await db.AssessmentRaters.AsNoTracking().Where(r => r.Status == AssessmentRaterStatuses.Invited)
            .Join(db.AssessmentSubjects.Where(x => x.SessionId == sessionId), r => r.SubjectId, x => x.Id, (r, _) => r.PersonId).ToListAsync(ct);
        var accounts = await access.FindUsersByEmployees(persons.Distinct().ToList(), ct);
        var pending = persons.Count(p => accounts.TryGetValue(p, out var u) && u == userId);
        return pending == 0 ? null : new AssessmentInvitationNotice(sessionId, pending, s.EndsOn);
    }

    public async Task<Guid?> AssessmentResultUser(Guid subjectId, CancellationToken ct = default)
    {
        var person = await db.AssessmentSubjects.AsNoTracking().Where(x => x.Id == subjectId && x.ReleasedAt != null).Select(x => (Guid?)x.PersonId).FirstOrDefaultAsync(ct);
        return person is { } p ? await access.FindUserByEmployee(p, ct) : null;
    }

    public async Task<TrainingEventAudience?> TrainingAudience(Guid eventId, CancellationToken ct = default)
    {
        if (await TrainingNotice(eventId, ct) is not { } n) return null;
        var persons = await Participants(eventId, ct);
        var (users, _) = await people.Reach([.. persons, n.Event.ResponsiblePersonId], ct);
        Guid? lead = users.TryGetValue(n.Event.ResponsiblePersonId, out var l) ? l : null;
        return new TrainingEventAudience(Notice(n.Event, n.Title, persons.Count, 0), persons.Where(users.ContainsKey).Select(p => users[p]).Where(u => u != lead).Distinct().ToList(), lead);
    }

    public async Task<TrainingEventRecipient?> TrainingRecipient(Guid eventId, Guid personId, CancellationToken ct = default)
    {
        if (await TrainingNotice(eventId, ct) is not { } n) return null;
        var persons = await Participants(eventId, ct);
        var lead = n.Event.ResponsiblePersonId == personId;
        if (!lead && !persons.Contains(personId)) return null;
        var (users, dismissed) = await people.Reach(lead ? [.. persons, personId] : [personId], ct);
        // Хто прив'язав Telegram, того HRM нагадає сама: відповідальному лишаються решта (ADR-0042, Q-296).
        var linked = lead ? await messenger.LinkedPersons(persons, ct) : new HashSet<Guid>();
        Guid? user = users.TryGetValue(personId, out var u) ? u : null;
        return lead
            ? new TrainingEventRecipient(Notice(n.Event, n.Title, persons.Count, persons.Count(p => !users.ContainsKey(p) && !dismissed.Contains(p) && !linked.Contains(p))), user, true)
            : new TrainingEventRecipient(Notice(n.Event, n.Title, 0, 0), user, false);
    }

    private Task<List<Guid>> Participants(Guid eventId, CancellationToken ct) =>
        db.TrainingParticipants.AsNoTracking().Where(p => p.EventId == eventId).Select(p => p.PersonId).ToListAsync(ct);

    private async Task<(TrainingEvent Event, string Title)?> TrainingNotice(Guid eventId, CancellationToken ct)
    {
        var row = await db.TrainingEvents.AsNoTracking().Where(e => e.Id == eventId).Join(db.Courses, e => e.CourseId, c => c.Id, (e, c) => new { e, c.Title }).FirstOrDefaultAsync(ct);
        return row is null ? null : (row.e, row.Title);
    }

    private static TrainingEventNotice Notice(TrainingEvent e, string title, int participants, int withoutAccount) =>
        new(e.Id, title, e.StartsAt, e.Location, e.OnlineLinkText, e.Status, e.RescheduleCount, participants, withoutAccount);

    public async Task<LearningPlanNotice?> Plan(Guid idpId, CancellationToken ct = default)
    {
        var p = await db.Idps.AsNoTracking().FirstOrDefaultAsync(x => x.Id == idpId, ct);
        if (p is null) return null;
        var dept = (await facts.GetDepartmentNames([p.DepartmentId], ct)).GetValueOrDefault(p.DepartmentId) ?? "";
        var user = await access.FindUserByEmployee(p.PersonId, ct);
        return new LearningPlanNotice(p.Id, user, p.OwnerUserId, p.PeriodFrom, p.PeriodTo, p.NextReviewOn, p.Status, p.DepartmentId, dept);
    }

    public async Task<LearningProgramNotice?> Program(Guid enrolmentId, CancellationToken ct = default)
    {
        var row = await db.Enrolments.AsNoTracking().Where(e => e.Id == enrolmentId).Join(db.Programs, e => e.ProgramId, p => p.Id, (e, p) => new { e, p.Title })
            .FirstOrDefaultAsync(ct);
        if (row is null) return null;
        var dues = await db.Assignments.AsNoTracking().Where(a => a.ProgramEnrolmentId == enrolmentId && a.Kind == AssignmentKinds.Mandatory).Select(a => a.DueOn).ToListAsync(ct);
        var dept = (await facts.GetDepartmentNames([row.e.DepartmentId], ct)).GetValueOrDefault(row.e.DepartmentId) ?? "";
        var user = await access.FindUserByEmployee(row.e.PersonId, ct);
        return new LearningProgramNotice(row.e.Id, user, row.Title, row.e.StartedOn, row.e.CourseIds.Length, dues.Max(), row.e.Status, dept);
    }

    public async Task<LearningNotice?> Get(Guid assignmentId, CancellationToken ct = default)
    {
        var row = await db.Assignments.AsNoTracking().Where(a => a.Id == assignmentId).Join(db.Courses, a => a.CourseId, c => c.Id, (a, c) => new { a, c.Title }).FirstOrDefaultAsync(ct);
        if (row is null) return null;
        var dept = (await facts.GetDepartmentNames([row.a.DepartmentId], ct)).GetValueOrDefault(row.a.DepartmentId) ?? "";
        return new LearningNotice(row.a.Id, row.a.UserId, row.Title, row.a.DueOn, row.a.Kind, row.a.Status, dept) { PersonId = row.a.PersonId };
    }

    public async Task<LearningTeamDigestInfo?> TeamDigest(Guid userId, CancellationToken ct = default)
    {
        var today = Kyiv.Today(time);
        var overdue = await db.Assignments.AsNoTracking().Where(a => a.Kind == AssignmentKinds.Mandatory && (a.Status == AssignmentStatuses.Assigned || a.Status == AssignmentStatuses.InProgress)
                                                                     && a.DueOn < today).Select(a => new { a.DepartmentId, a.UserId }).ToListAsync(ct);
        // Один запит призначень ролей на всі підрозділи з простроченими (а не по запиту на підрозділ).
        var holders = await access.FindUsersByPermission(DevelopmentPermissionCodes.TeamRead, overdue.Select(o => o.DepartmentId).Distinct().ToList(), ct);
        var mine = holders.Where(kv => kv.Value.Any(u => u.UserId == userId)).Select(kv => kv.Key).ToList();
        if (mine.Count == 0) return null;
        var rows = overdue.Where(o => mine.Contains(o.DepartmentId)).ToList();
        var names = await facts.GetDepartmentNames(mine, ct);
        return new LearningTeamDigestInfo(rows.Count, rows.Count(r => r.UserId == null), mine.Count == 1 ? names.GetValueOrDefault(mine[0]) ?? "" : "кілька підрозділів");
    }

    public async Task<LearningRequestNotice?> Request(Guid learningRequestId, CancellationToken ct = default)
    {
        var r = await db.Requests.AsNoTracking().FirstOrDefaultAsync(x => x.Id == learningRequestId, ct);
        if (r is null) return null;
        var dept = (await facts.GetDepartmentNames([r.DepartmentId], ct)).GetValueOrDefault(r.DepartmentId) ?? "";
        return new LearningRequestNotice(r.Id, r.HrRequestNumber, dept);
    }
}
