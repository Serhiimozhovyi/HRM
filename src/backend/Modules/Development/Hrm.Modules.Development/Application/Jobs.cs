using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Platform.Messaging;
using Hrm.Platform.Features;
using Hrm.Platform.Persistence;
using Hrm.Platform.Work;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.Development.Application;

/// <summary>
/// Джоби Development. Кожен елемент — у власному DI-scope (збій одного не зупиняє решту), вибірки — keyset-сторінками до кінця. Тогол <c>development</c>
/// вимкнено — нічого не робимо (0).
/// </summary>
internal sealed class DevelopmentJobs(
    DevelopmentDbContext db, IServiceScopeFactory scopes, IFeatureToggles toggles, ISettings settings, IAccessDirectory access, LearningPeople people, ILmsGateway gateway,
    ReserveHoldings holdings, TimeProvider time, ILogger<DevelopmentJobs> logger)
    : IDevelopmentJobs
{
    private const int Batch = 200;
    internal const int MaxHrAttempts = 20;
    internal static readonly TimeSpan HrPause = TimeSpan.FromMinutes(15);

    public async Task<int> RunDaily(CancellationToken ct = default)
    {
        if (!await toggles.IsEnabled(DevelopmentFeatureKeys.Module, ct)) return 0;
        var today = Kyiv.Today(time);
        var soon = Math.Clamp(await settings.Get(DevelopmentSettings.DueSoonDays, DevelopmentSettings.DefaultDueSoonDays, ct), 1, 60);
        var edge = today.AddDays(soon);
        var done = 0;

        // 1. Звірка з Org (по особах).
        var afterPerson = Guid.Empty;
        while (true)
        {
            var persons = await db.Assignments.AsNoTracking().Where(a => (a.Status == AssignmentStatuses.Assigned || a.Status == AssignmentStatuses.InProgress) && a.PersonId.CompareTo(afterPerson) > 0)
                .Select(a => a.PersonId).Distinct().OrderBy(p => p).Take(Batch).ToListAsync(ct);
            foreach (var person in persons) done += await Each(person.ToString(), (w, c) => w.Reconcile(person, c), ct);
            if (persons.Count < Batch) break;
            afterPerson = persons[^1];
        }

        // 2. Кроки нагадувань (наздоганяння: пропущений простоєм крок виконується, повтор у той самий день — ні).
        var after = Guid.Empty;
        while (true)
        {
            var ids = await db.Assignments.AsNoTracking().Where(a => a.Id.CompareTo(after) > 0 && (a.Status == AssignmentStatuses.Assigned || a.Status == AssignmentStatuses.InProgress)
                    && (!db.ReminderSteps.Any(s => s.AssignmentId == a.Id && s.Step == ReminderSteps.Assigned)
                        || (a.Kind == AssignmentKinds.Mandatory && a.DueOn != null && a.DueOn <= edge
                            && db.ReminderSteps.Count(s => s.AssignmentId == a.Id && s.Step != ReminderSteps.Assigned) < 2)))
                .OrderBy(a => a.Id).Select(a => a.Id).Take(Batch).ToListAsync(ct);
            foreach (var id in ids) done += await Each(id.ToString(), (w, c) => w.Remind(id, today, soon, c), ct);
            if (ids.Count < Batch) break;
            after = ids[^1];
        }

        // 3. Записи на програми: усі обов'язкові пройдено — completed; відносини закінчились — cancelled (employment_ended).
        var afterEnrolment = Guid.Empty;
        while (true)
        {
            var ids = await db.Enrolments.AsNoTracking().Where(e => e.Id.CompareTo(afterEnrolment) > 0 && e.Status == EnrolmentStatuses.Active)
                .OrderBy(e => e.Id).Select(e => e.Id).Take(Batch).ToListAsync(ct);
            foreach (var id in ids) done += await Each(id.ToString(), (w, c) => w.ReconcileEnrolment(id, today, c), ct);
            if (ids.Count < Batch) break;
            afterEnrolment = ids[^1];
        }

        // 4. Номінації резерву (тогл development.reserve): звільнення → employment_ended, резервіст обіймає ключову посаду (знімок або відносини Org,
        //    зокрема сумісництво) → appointed, архів посади → key_position_archived; інакше — оновлення підрозділу-знімка резервіста; звільнений наставник
        //    стирається. Дані Org — одним запитом на сторінку (місця роботи резервістів і наставників, посади резервістів); кожна номінація — власний scope.
        if (await toggles.IsEnabled(DevelopmentFeatureKeys.Reserve, ct))
        {
            var afterNomination = Guid.Empty;
            while (true)
            {
                var page = await db.Nominations.AsNoTracking().Where(n => n.Id.CompareTo(afterNomination) > 0 && n.Status == NominationStatuses.Active)
                    .OrderBy(n => n.Id).Select(n => new { n.Id, n.PersonId, n.MentorPersonId }).Take(Batch).ToListAsync(ct);
                var placements = await people.Placements(page.Select(n => n.PersonId).Concat(page.Where(n => n.MentorPersonId != null).Select(n => n.MentorPersonId!.Value)), ct);
                var held = await holdings.Of(page.Select(n => n.PersonId).ToList(), includeFuture: false, ct);
                foreach (var n in page)
                {
                    var facts = new NominationOrgFacts(placements.GetValueOrDefault(n.PersonId), held[n.PersonId],
                        n.MentorPersonId is { } m ? placements.GetValueOrDefault(m) : null);
                    done += await Each(n.Id.ToString(), (w, c) => w.ReconcileNomination(n.Id, facts, c), ct);
                }
                if (page.Count < Batch) break;
                afterNomination = page[^1].Id;
            }
        }

        // 5. ІПР (тогл development.idp): звільнення → cancelled (employment_ended; призначення скасовує звірка кроку 1, записи — крок 3); підрозділ-знімок;
        //    дії курсу й програми закриває пройдене навчання; власнику — development.idp-review-due за review-notice-days до перегляду (раз на дату).
        if (await toggles.IsEnabled(DevelopmentFeatureKeys.Idp, ct))
        {
            var notice = await DevelopmentSettings.Bounded(settings, DevelopmentSettings.IdpReviewNoticeDays, DevelopmentSettings.DefaultIdpReviewNoticeDays, 0, 90, logger, ct);
            var afterPlan = Guid.Empty;
            while (true)
            {
                var page = await db.Idps.AsNoTracking().Where(p => p.Id.CompareTo(afterPlan) > 0 && (p.Status == IdpStatuses.Draft || p.Status == IdpStatuses.Active))
                    .OrderBy(p => p.Id).Select(p => new { p.Id, p.PersonId }).Take(Batch).ToListAsync(ct);
                var placements = await people.Placements(page.Select(p => p.PersonId), ct);
                foreach (var p in page)
                {
                    var pl = placements.GetValueOrDefault(p.PersonId);
                    done += await Each(p.Id.ToString(), (w, c) => w.ReconcilePlan(p.Id, pl, today, notice, c), ct);
                }
                if (page.Count < Batch) break;
                afterPlan = page[^1].Id;
            }
        }

        // 6. Оціночні сесії (тогл development.assessment): звільнені зникають з незавершених сесій, підрозділ-знімок; строк минув — завершення; нагадування
        //    тим, хто ще не відповів, за remind-days до кінця (раз на дату).
        if (await toggles.IsEnabled(DevelopmentFeatureKeys.Assessment, ct))
        {
            var remind = await DevelopmentSettings.Bounded(settings, DevelopmentSettings.AssessmentRemindDays, DevelopmentSettings.DefaultAssessmentRemindDays, 0, 30, logger, ct);
            var ids = await db.AssessmentSessions.AsNoTracking().Where(s => s.Status == AssessmentSessionStatuses.Draft || s.Status == AssessmentSessionStatuses.Active)
                .OrderBy(s => s.Id).Select(s => s.Id).ToListAsync(ct);
            foreach (var id in ids) done += await Each(id.ToString(), (w, c) => w.ReconcileAssessment(id, today, remind, c), ct);
        }
        return done;
    }

    public async Task<int> RunTriggers(CancellationToken ct = default)
    {
        if (!await toggles.IsEnabled(DevelopmentFeatureKeys.Module, ct)) return 0;
        await using var scope = scopes.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<TriggerDetector>().Run(TriggerRunReasons.Schedule, ct);
        return result.Hires + result.Transfers + result.Managers;
    }

    public async Task<int> RunSync(CancellationToken ct = default)
    {
        if (!await toggles.IsEnabled(DevelopmentFeatureKeys.Module, ct)) return 0;
        var now = time.GetUtcNow();
        var done = 0;

        // 0. Звірка необроблених запитів із HR Admin: запит, який hr-requests-sync повернув кадровику (тогл вимикали, передача не вдалася) чи який закрито,
        //    стає «returned» — його не можна призначити поверх ручної роботи HR, і він не висить у вхідних адміністратора навчання.
        var afterNew = Guid.Empty;
        while (true)
        {
            var ids = await db.Requests.AsNoTracking().Where(r => r.Id.CompareTo(afterNew) > 0 && r.Status == LearningRequestStatuses.New)
                .OrderBy(r => r.Id).Select(r => r.Id).Take(Batch).ToListAsync(ct);
            foreach (var id in ids) done += await Each(id.ToString(), (w, c) => w.ReconcileRequest(id, c), ct);
            if (ids.Count < Batch) break;
            afterNew = ids[^1];
        }

        // 1. Збій «Виконано»/«Повернути» у HR Admin: повтор не частіше ніж раз на 15 хв, до 20 разів.
        var after = Guid.Empty;
        while (true)
        {
            var ids = await db.Requests.AsNoTracking().Where(r => r.Id.CompareTo(after) > 0 && r.Status != LearningRequestStatuses.New && r.HrDoneAt == null && r.HrAttempts < MaxHrAttempts
                                                                  && (r.HrNextAttemptAt == null || r.HrNextAttemptAt <= now))
                .OrderBy(r => r.Id).Select(r => r.Id).Take(Batch).ToListAsync(ct);
            foreach (var id in ids) done += await Each(id.ToString(), (w, c) => w.RetryHr(id, c), ct);
            if (ids.Count < Batch) break;
            after = ids[^1];
        }

        // 2. Запис на курси через адаптер (лише з тоглом синхронізації й адаптером, що вміє записувати: manual і moodle-заготовка — ні).
        if (gateway.Capabilities.Enrol && await toggles.IsEnabled(DevelopmentFeatureKeys.LmsSync, ct))
        {
            after = Guid.Empty;
            while (true)
            {
                var ids = await db.Assignments.AsNoTracking().Where(a => a.Id.CompareTo(after) > 0
                                                                         && (a.LmsEnrolStatus == EnrolStatuses.Pending || a.LmsEnrolStatus == EnrolStatuses.UnenrolPending || a.LmsEnrolStatus == EnrolStatuses.Failed)
                                                                         && (a.LmsNextAttemptAt == null || a.LmsNextAttemptAt <= now))
                    .OrderBy(a => a.Id).Select(a => a.Id).Take(Batch).ToListAsync(ct);
                foreach (var id in ids) done += await Each(id.ToString(), (w, c) => w.Push(id, c), ct);
                if (ids.Count < Batch) break;
                after = ids[^1];
            }
        }

        // 3. Події тригерів завершених проходів (ADR-0023): кожна — власний scope і транзакція. Утримані переведення й керівники чекають рішення.
        if (await toggles.IsEnabled(DevelopmentFeatureKeys.Rules, ct)) done += await ApplyTriggerEvents(ct);
        return done;
    }

    private async Task<int> ApplyTriggerEvents(CancellationToken ct)
    {
        var tree = new SubtreeCache();
        var done = 0;
        var after = Guid.Empty;
        var guarded = LearningTriggers.Guarded.ToList();
        while (true)
        {
            var ids = await db.TriggerEvents.AsNoTracking().Where(e => e.ProcessedAt == null && e.Id.CompareTo(after) > 0)
                .Join(db.TriggerRuns, e => e.RunId, r => r.Id, (e, r) => new { e.Id, e.Trigger, r.Status, r.FinishedAt })
                .Where(x => x.FinishedAt != null && (x.Status == TriggerRunStatuses.Finished || x.Status == TriggerRunStatuses.Confirmed
                                                     || (!guarded.Contains(x.Trigger) && x.Status != TriggerRunStatuses.Running)))
                .OrderBy(x => x.Id).Select(x => x.Id).Take(Batch).ToListAsync(ct);
            foreach (var id in ids)
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    if (await scope.ServiceProvider.GetRequiredService<RuleApplier>().Apply(id, tree, ct)) done++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning("Подію тригера {Key} не застосовано ({ErrorType}); наступний запуск спробує знову", id, ex.GetType().Name);
                }
            }
            if (ids.Count < Batch) break;
            after = ids[^1];
        }
        return done;
    }

    public async Task<int> RunLmsPull(CancellationToken ct = default)
    {
        if (!await toggles.IsEnabled(DevelopmentFeatureKeys.Module, ct) || !await toggles.IsEnabled(DevelopmentFeatureKeys.LmsSync, ct)) return 0;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var report = await scope.ServiceProvider.GetRequiredService<LmsPuller>().Pull(false, null, ct);
            return report is null ? 0 : report.Created + report.Updated + report.Archived + report.Restored;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Знімок LMS не отримано ({ErrorType}); наступний запуск спробує знову", ex.GetType().Name);
            return 0;
        }
    }

    public async Task<int> RunWeekly(CancellationToken ct = default)
    {
        if (!await toggles.IsEnabled(DevelopmentFeatureKeys.Module, ct) || !await toggles.IsEnabled(DevelopmentFeatureKeys.Reminders, ct)) return 0;
        var today = Kyiv.Today(time);
        var departments = await db.Assignments.AsNoTracking().Where(a => a.Kind == AssignmentKinds.Mandatory && (a.Status == AssignmentStatuses.Assigned || a.Status == AssignmentStatuses.InProgress)
                                                                         && a.DueOn < today).Select(a => a.DepartmentId).Distinct().ToListAsync(ct);
        var users = new HashSet<Guid>();
        foreach (var chunk in departments.Chunk(500))
            foreach (var list in (await access.FindUsersByPermission(DevelopmentPermissionCodes.TeamRead, chunk, ct)).Values)
                foreach (var u in list) users.Add(u.UserId);
        var week = Kyiv.Week(today);
        foreach (var user in users) db.Publish(new LearningTeamDigest(user, week), time);
        if (users.Count > 0) await db.SaveChangesAsync(ct);
        return users.Count;
    }

    public async Task<int> RunNeed(CancellationToken ct = default)
    {
        if (!await toggles.IsEnabled(DevelopmentFeatureKeys.Module, ct) || !await toggles.IsEnabled(DevelopmentFeatureKeys.Events, ct)) return 0;
        var done = 0;
        var ids = await db.NeedCalcs.AsNoTracking().Where(c => c.Status == NeedCalcStatuses.Running).OrderBy(c => c.CreatedAt).ThenBy(c => c.Id).Select(c => c.Id).Take(Batch).ToListAsync(ct);
        foreach (var id in ids)
        {
            // Кожен розрахунок — власний scope: збій одного не зупиняє решту (NeedCalculator сам переводить його в failed).
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<NeedCalculator>().Run(id, ct);
                done++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning("Розрахунок потреби {Key} не завершено ({ErrorType}); наступний запуск спробує знову", id, ex.GetType().Name);
            }
        }
        return done;
    }

    public async Task<int> RunEvents(CancellationToken ct = default)
    {
        if (!await toggles.IsEnabled(DevelopmentFeatureKeys.Module, ct) || !await toggles.IsEnabled(DevelopmentFeatureKeys.Events, ct)) return 0;
        var now = time.GetUtcNow();
        var steps = EventReminderRules.Parse(await settings.Get(TrainingEventWorker.ReminderSteps, EventReminderRules.DefaultSteps, ct));
        var edge = now + steps.Max(s => s.Before);
        var done = 0;
        var starting = await db.TrainingEvents.AsNoTracking().Where(e => e.Status == TrainingEventStatuses.Planned && e.StartsAt <= now)
            .OrderBy(e => e.StartsAt).ThenBy(e => e.Id).Select(e => e.Id).ToListAsync(ct);
        foreach (var id in starting) done += await EachEvent(id, (w, c) => w.Start(id, c), ct);
        var soon = await db.TrainingEvents.AsNoTracking().Where(e => e.Status == TrainingEventStatuses.Planned && e.StartsAt > now && e.StartsAt <= edge)
            .OrderBy(e => e.StartsAt).ThenBy(e => e.Id).Select(e => e.Id).ToListAsync(ct);
        foreach (var id in soon) done += await EachEvent(id, (w, c) => w.Remind(id, steps, c), ct);
        if (!await toggles.IsEnabled(DevelopmentFeatureKeys.Rating, ct)) return done;
        var delay = await DevelopmentSettings.Bounded(settings, DevelopmentSettings.RatingReminderDays, DevelopmentSettings.DefaultRatingReminderDays, 0, 30, logger, ct);
        var window = await TrainingRatings.WindowDays(settings, logger, ct);
        var (since, until) = (now.AddDays(-window), now.AddDays(-delay));
        var held = await db.TrainingEvents.AsNoTracking().Where(e => e.Status == TrainingEventStatuses.Done && e.FactAt >= since && e.FactAt <= until
                && db.TrainingParticipants.Any(p => p.EventId == e.Id && p.Attended == true && p.PersonId != e.ResponsiblePersonId
                    && !db.EventRatings.Any(r => r.EventId == e.Id && r.PersonId == p.PersonId)
                    && !db.EventReminders.Any(r => r.EventId == e.Id && r.PersonId == p.PersonId && r.Step == EventReminderSteps.Rate)))
            .OrderBy(e => e.FactAt).ThenBy(e => e.Id).Select(e => e.Id).ToListAsync(ct);
        foreach (var id in held) done += await EachEvent(id, (w, c) => w.AskRating(id, c), ct);
        return done;
    }

    public async Task<int> RunMonthlyReport(CancellationToken ct = default)
    {
        if (!await toggles.IsEnabled(DevelopmentFeatureKeys.Module, ct) || !await toggles.IsEnabled(DevelopmentFeatureKeys.Events, ct)) return 0;
        var hour = await DevelopmentSettings.Bounded(settings, MonthlyReports.ReportHour, MonthlyReports.DefaultReportHour, 0, 23, logger, ct);
        if (TimeZoneInfo.ConvertTime(time.GetUtcNow(), Kyiv.Zone).Hour < hour) return 0;
        List<string> months;
        await using (var scope = scopes.CreateAsyncScope()) months = await scope.ServiceProvider.GetRequiredService<MonthlyReports>().Due(ct);
        var done = 0;
        foreach (var month in months)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<MonthlyReports>().Generate(month, byJob: true, ct);
                done++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning("Місячний звіт {Month} не сформовано ({ErrorType}); наступний запуск спробує знову", month, ex.GetType().Name);
            }
        }
        return done;
    }

    private async Task<int> EachEvent(Guid id, Func<TrainingEventWorker, CancellationToken, Task<bool>> action, CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            return await action(scope.ServiceProvider.GetRequiredService<TrainingEventWorker>(), ct) ? 1 : 0;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Захід {Key} не оброблено джобою ({ErrorType}); наступний запуск спробує знову", id, ex.GetType().Name);
            return 0;
        }
    }

    public async Task<int> RunRetention(CancellationToken ct = default)
    {
        if (!await toggles.IsEnabled(DevelopmentFeatureKeys.Module, ct)) return 0;
        var today = Kyiv.Today(time);
        var now = time.GetUtcNow();
        var done = 0;

        // 1. Після звільнення (3 роки): призначення, проходження, нагадування, зв'язки учня.
        var years = Math.Clamp(await settings.Get(DevelopmentSettings.RetentionYearsAfterExit, DevelopmentSettings.DefaultRetentionYears, ct), 1, 50);
        var after = Guid.Empty;
        while (true)
        {
            var persons = await db.Assignments.AsNoTracking().Where(a => a.PersonId.CompareTo(after) > 0).Select(a => a.PersonId)
                .Union(db.Completions.AsNoTracking().Where(c => c.PersonId.CompareTo(after) > 0).Select(c => c.PersonId))
                .Union(db.Nominations.AsNoTracking().Where(n => n.PersonId.CompareTo(after) > 0).Select(n => n.PersonId))
                .Union(db.Nominations.AsNoTracking().Where(n => n.MentorPersonId != null && n.MentorPersonId.Value.CompareTo(after) > 0).Select(n => n.MentorPersonId!.Value))
                .Union(db.ReserveProposalDecisions.AsNoTracking().Where(d => d.PersonId.CompareTo(after) > 0).Select(d => d.PersonId))
                .Union(db.Idps.AsNoTracking().Where(p => p.PersonId.CompareTo(after) > 0).Select(p => p.PersonId))
                .Union(db.AssessmentSubjects.AsNoTracking().Where(x => x.PersonId.CompareTo(after) > 0).Select(x => x.PersonId))
                .Union(db.AssessmentRaters.AsNoTracking().Where(r => r.PersonId.CompareTo(after) > 0).Select(r => r.PersonId))
                .Union(db.TrainingParticipants.AsNoTracking().Where(p => p.PersonId.CompareTo(after) > 0).Select(p => p.PersonId))
                .Union(db.BriefingParticipants.AsNoTracking().Where(p => p.PersonId.CompareTo(after) > 0).Select(p => p.PersonId))
                .Distinct().OrderBy(p => p).Take(Batch).ToListAsync(ct);
            // Місце роботи всієї сторінки — одним викликом Org; до обробки йдуть лише ті, чий строк минув.
            var before = today.AddYears(-years);
            var placements = await people.Placements(persons, ct);
            foreach (var person in persons.Where(p => placements.GetValueOrDefault(p) is { Active: false, LastEnd: { } end } && end < before))
                done += await Each(person.ToString(), (w, c) => w.PurgePerson(person, before, c), ct);
            if (persons.Count < Batch) break;
            after = persons[^1];
        }

        // 2. Скасовані без проходження, обміни, запити HR, архівні курси без призначень.
        var cancelled = now.AddDays(-await settings.Get(DevelopmentSettings.CancelledRetentionDays, DevelopmentSettings.DefaultCancelledRetentionDays, ct));
        while (true)
        {
            var ids = await db.Assignments.AsNoTracking().Where(a => a.Status == AssignmentStatuses.Cancelled && a.CancelledAt < cancelled && a.CompletionId == null)
                .OrderBy(a => a.Id).Select(a => a.Id).Take(Batch).ToListAsync(ct);
            if (ids.Count == 0) break;
            var removed = await Each("cancelled", (w, c) => w.PurgeAssignments(ids, c), ct);
            done += removed;
            if (removed == 0) break;
        }
        done += await Each("misc", (w, c) => w.PurgeMisc(now, c), ct);
        return done;
    }

    private async Task<int> Each(string key, Func<DevelopmentWorker, CancellationToken, Task<bool>> action, CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            return await action(scope.ServiceProvider.GetRequiredService<DevelopmentWorker>(), ct) ? 1 : 0;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Елемент {Key} не оброблено джобою ({ErrorType}); наступний запуск спробує знову", key, ex.GetType().Name);
            return 0;
        }
    }
}

/// <summary>Обробка одного елемента джобою (власний scope = власний <see cref="DevelopmentDbContext"/>).</summary>
internal sealed class DevelopmentWorker(
    DevelopmentDbContext db, LearningPeople people, IAccessDirectory access, IFeatureToggles toggles, ISettings settings, IHrTrainingRequests hr, ILmsGateway gateway,
    ProgramProgress progress, AssessmentCloser assessments, IEnumerable<IAutomationExclusions> exclusions, IMessengerReach messenger, TimeProvider time, ILogger<DevelopmentWorker> logger)
{
    public async Task<bool> Reconcile(Guid personId, CancellationToken ct)
    {
        var rows = await db.Assignments.Where(a => a.PersonId == personId && (a.Status == AssignmentStatuses.Assigned || a.Status == AssignmentStatuses.InProgress)).ToListAsync(ct);
        if (rows.Count == 0) return false;
        var pl = (await people.Placements([personId], ct)).GetValueOrDefault(personId);
        if (pl is null) return false;
        var user = await access.FindUserByEmployee(personId, ct);
        var now = time.GetUtcNow();
        var changed = false;
        foreach (var a in rows)
        {
            if (!pl.Active)
            {
                a.Cancel(now, CancelReasons.EmploymentEnded);
                changed = true;
            }
            else
            {
                if (pl.DepartmentId is { } d && (a.DepartmentId != d || a.EmploymentId != pl.EmploymentId))
                {
                    a.SetPlacement(pl.EmploymentId, d);
                    changed = true;
                }
                if (a.UserId != user)
                {
                    a.SetUser(user);
                    changed = true;
                }
            }
            if (changed) db.Touch(a);
        }
        if (changed) await db.SaveChangesAsync(ct);
        return changed;
    }

    public async Task<bool> Remind(Guid assignmentId, DateOnly today, int soonDays, CancellationToken ct)
    {
        var a = await db.Assignments.FirstOrDefaultAsync(x => x.Id == assignmentId && (x.Status == AssignmentStatuses.Assigned || x.Status == AssignmentStatuses.InProgress), ct);
        if (a is null) return false;
        var steps = await db.ReminderSteps.AsNoTracking().Where(s => s.AssignmentId == assignmentId).Select(s => s.Step).ToListAsync(ct);
        var done = steps.ToHashSet();
        var remindersOn = await toggles.IsEnabled(DevelopmentFeatureKeys.Reminders, ct);
        var now = time.GetUtcNow();
        var status = a.UserId is null && (await messenger.LinkedPersons([a.PersonId], ct)).Count == 0 ? ReminderStatuses.SkippedNoUser : !remindersOn ? ReminderStatuses.SkippedToggle
            : await exclusions.Covers(a.PersonId, ct) ? ReminderStatuses.SkippedExcluded : ReminderStatuses.Sent;
        var any = false;

        if (!done.Contains(ReminderSteps.Assigned))
        {
            db.ReminderSteps.Add(new ReminderStep(a.Id, ReminderSteps.Assigned, status, now));
            if (status == ReminderStatuses.Sent) a.RaiseAssigned();
            any = true;
        }
        foreach (var step in ReminderRules.Due(a.Kind, a.Status, a.DueOn, today, soonDays, done))
        {
            // Дедлайн уже минув, а «за 7 днів» не було: лише «прострочено», пропущений крок фіксуємо.
            if (step == ReminderSteps.Overdue && !done.Contains(ReminderSteps.DueSoon))
                db.ReminderSteps.Add(new ReminderStep(a.Id, ReminderSteps.DueSoon, ReminderStatuses.SkippedLate, now));
            db.ReminderSteps.Add(new ReminderStep(a.Id, step, status, now));
            if (status == ReminderStatuses.Sent)
            {
                if (step == ReminderSteps.DueSoon) a.RaiseDueSoon();
                else a.RaiseOverdue();
            }
            any = true;
        }
        if (!any) return false;
        db.Touch(a);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            db.ChangeTracker.Clear();
            return false;
        }
        return true;
    }

    public async Task<bool> RetryHr(Guid id, CancellationToken ct)
    {
        var r = await db.Requests.FirstOrDefaultAsync(x => x.Id == id && x.HrDoneAt == null && x.Status != LearningRequestStatuses.New, ct);
        if (r is null) return false;
        var now = time.GetUtcNow();
        try
        {
            if (r.Status == LearningRequestStatuses.Assigned && r.AssignmentId is { } assignment) await hr.Complete(r.HrRequestId, assignment, r.HandledByUserId ?? Guid.Empty, ct);
            else await hr.Release(r.HrRequestId, r.HandledByUserId ?? Guid.Empty, ct);
            r.HrDone(now);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            r.HrAttempt(now + DevelopmentJobs.HrPause);
        }
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>Необроблений запит, який HR Admin уже не передає в розвиток (повернуто кадровику, закрито, скасовано): запис стає «returned».</summary>
    public async Task<bool> ReconcileRequest(Guid id, CancellationToken ct)
    {
        var r = await db.Requests.FirstOrDefaultAsync(x => x.Id == id && x.Status == LearningRequestStatuses.New, ct);
        if (r is null) return false;
        var info = await hr.Get(r.HrRequestId, ct);
        if (info is { HandedToDevelopment: true }) return false;
        if (!r.Withdraw(time.GetUtcNow())) return false;
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> Push(Guid id, CancellationToken ct)
    {
        // Адаптер не вміє записувати (manual, moodle-заготовка): стан не чіпаємо, запис іде вивантаженням.
        if (!gateway.Capabilities.Enrol) return false;
        var a = await db.Assignments.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null || a.LmsEnrolStatus is not (EnrolStatuses.Pending or EnrolStatuses.UnenrolPending or EnrolStatuses.Failed)) return false;
        var course = await db.Courses.AsNoTracking().FirstAsync(c => c.Id == a.CourseId, ct);
        var now = time.GetUtcNow();
        if (course.ExtRef is null)
        {
            a.ResetEnrol(EnrolStatuses.NotNeeded);
            await db.SaveChangesAsync(ct);
            return false;
        }
        var key = (await people.LearnerKeys([a.PersonId], ct)).GetValueOrDefault(a.PersonId);
        if (key is null)
        {
            a.ResetEnrol(EnrolStatuses.NoLearner);
            db.Touch(a);
            await db.SaveChangesAsync(ct);
            return true;
        }
        var alertAfter = Math.Clamp(await settings.Get(DevelopmentSettings.PushAlertAfter, DevelopmentSettings.DefaultPushAlertAfter, ct), 1, 100);
        var unenrol = a.LmsEnrolStatus == EnrolStatuses.UnenrolPending || (a.LmsEnrolStatus == EnrolStatuses.Failed && !a.IsActive);
        LmsEnrolResult result;
        try
        {
            var enrolment = new LmsEnrolment(a.Id, course.ExtRef, key, null);
            result = unenrol ? await gateway.Unenrol(enrolment, ct) : await gateway.Enrol(enrolment, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            result = new LmsEnrolResult(false, "adapter_error");
        }
        if (result.Ok)
        {
            if (unenrol) a.Unenrolled();
            else a.Enrolled();
        }
        else a.EnrolFailed(now, result.ErrorCode ?? "error", alertAfter);
        db.Touch(a);
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>Ретенція особи: через <paramref name="before"/> після кінця останніх трудових відносин стираємо все, окрім запису про курс.</summary>
    public async Task<bool> PurgePerson(Guid personId, DateOnly before, CancellationToken ct)
    {
        var pl = (await people.Placements([personId], ct)).GetValueOrDefault(personId);
        if (pl is null || pl.Active || pl.LastEnd is not { } end || end >= before) return false;
        var ids = await db.Assignments.AsNoTracking().Where(a => a.PersonId == personId).Select(a => a.Id).ToListAsync(ct);
        // ІПР з цілями, діями й переглядами (каскад) — 3 роки після звільнення; повідомлення про них видаляє Notifications (development.plans-purged).
        var plans = await db.Idps.Where(p => p.PersonId == personId).ToListAsync(ct);
        if (plans.Count > 0)
        {
            var planIds = plans.Select(p => p.Id).ToList();
            db.IdpReviews.RemoveRange(await db.IdpReviews.Where(r => planIds.Contains(r.IdpId)).ToListAsync(ct));
            db.IdpActions.RemoveRange(await db.IdpActions.Where(a => planIds.Contains(a.IdpId)).ToListAsync(ct));
            db.IdpGoals.RemoveRange(await db.IdpGoals.Where(g => planIds.Contains(g.IdpId)).ToListAsync(ct));
            db.Idps.RemoveRange(plans);
            db.Publish(new DevelopmentPlansPurged(planIds), time);
        }
        // Оцінювання особи з анкетами й відповідями (каскад) і її участь як оцінювача в інших.
        var assessed = await db.AssessmentSubjects.Where(x => x.PersonId == personId).ToListAsync(ct);
        if (assessed.Count > 0)
        {
            db.AssessmentSubjects.RemoveRange(assessed);
            db.Publish(new AssessmentsPurged([], assessed.Select(x => x.Id).ToList()), time);
        }
        var assessedIds = assessed.Select(x => x.Id).ToList();
        db.AssessmentRaters.RemoveRange(await db.AssessmentRaters.Where(r => r.PersonId == personId && !assessedIds.Contains(r.SubjectId)).ToListAsync(ct));
        db.Completions.RemoveRange(await db.Completions.Where(c => c.PersonId == personId).ToListAsync(ct));
        db.LearnerLinks.RemoveRange(await db.LearnerLinks.Where(l => l.PersonId == personId).ToListAsync(ct));
        await RemoveAssignments(ids, ct);
        db.Enrolments.RemoveRange(await db.Enrolments.Where(e => e.PersonId == personId).ToListAsync(ct));
        // Обов'язкове навчання: участь у заходах та інструктажах (кількості лишаються в сформованих місячних звітах).
        db.TrainingParticipants.RemoveRange(await db.TrainingParticipants.Where(p => p.PersonId == personId).ToListAsync(ct));
        db.BriefingParticipants.RemoveRange(await db.BriefingParticipants.Where(p => p.PersonId == personId).ToListAsync(ct));
        // Резерв: номінації особи з переглядами (каскад) — 3 роки після звільнення; запис «наставник» звільненого стирається.
        db.ReserveProposalDecisions.RemoveRange(await db.ReserveProposalDecisions.Where(d => d.PersonId == personId).ToListAsync(ct));
        db.Nominations.RemoveRange(await db.Nominations.Where(n => n.PersonId == personId).ToListAsync(ct));
        foreach (var n in await db.Nominations.Where(n => n.MentorPersonId == personId && n.PersonId != personId).ToListAsync(ct))
        {
            n.ForgetMentor();
            db.Touch(n);
        }
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>
    /// Автозакриття номінації (<see cref="NominationRules.AutoCloseReason"/>): звільнення, призначення на ключову посаду (знімок <c>placement_seen</c> або
    /// чинні відносини Org, зокрема сумісництво), архів посади. Інакше оновлює підрозділ-знімок резервіста (область керівника) і стирає звільненого
    /// наставника. Дані Org — зі сторінки джоби (<see cref="NominationOrgFacts"/>). Жодних подій.
    /// </summary>
    public async Task<bool> ReconcileNomination(Guid id, NominationOrgFacts facts, CancellationToken ct)
    {
        var n = await db.Nominations.FirstOrDefaultAsync(x => x.Id == id && x.Status == NominationStatuses.Active, ct);
        if (n is null) return false;
        var k = await db.KeyPositions.AsNoTracking().FirstAsync(x => x.Id == n.KeyPositionId, ct);
        var pl = facts.Person;
        // Немає даних Org про особу (pl null) — не закриваємо: порожня відповідь не означає звільнення.
        var reason = NominationRules.AutoCloseReason(pl?.Active ?? true, facts.Held.Contains((k.PositionId, k.DepartmentId)), !k.IsActive);
        var changed = false;
        if (reason is not null)
        {
            n.Close(reason, time.GetUtcNow());
            changed = true;
        }
        else
        {
            if (pl?.DepartmentId is { } d && d != n.DepartmentId)
            {
                n.SetDepartment(d);
                changed = true;
            }
            // Наставник звільнився (дані Org є й відносин немає) — запис стирається: наставник — активний працівник.
            if (n.MentorPersonId is not null && facts.Mentor is { Active: false })
            {
                n.ForgetMentor();
                changed = true;
            }
        }
        if (!changed) return false;
        db.Touch(n);
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>
    /// ІПР (<c>development-daily</c>): звільнення (дані Org є, активних відносин немає) — <c>cancelled</c> (<c>employment_ended</c>); інакше підрозділ-знімок,
    /// закриття дій курсу й програми пройденим навчанням (<c>done_by = learning</c>), стан цілей і нагадування власнику про перегляд (раз на дату).
    /// </summary>
    public async Task<bool> ReconcilePlan(Guid id, Hrm.Modules.Org.Contracts.PersonPlacement? pl, DateOnly today, int noticeDays, CancellationToken ct)
    {
        var p = await db.Idps.FirstOrDefaultAsync(x => x.Id == id && (x.Status == IdpStatuses.Draft || x.Status == IdpStatuses.Active), ct);
        if (p is null) return false;
        if (pl is { Active: false })
        {
            p.Cancel(time.GetUtcNow(), null, IdpCancelReasons.EmploymentEnded);
            db.Touch(p);
            await db.SaveChangesAsync(ct);
            return true;
        }
        if (pl?.DepartmentId is { } d && d != p.DepartmentId) p.SetDepartment(d);
        if (p.IsActive)
        {
            var actions = await db.IdpActions.Where(a => a.IdpId == id).ToListAsync(ct);
            var assignmentIds = actions.Where(a => a.IsOpen && a.Kind == IdpActionKinds.Course && a.AssignmentId != null).Select(a => a.AssignmentId!.Value).ToList();
            var enrolmentIds = actions.Where(a => a.IsOpen && a.Kind == IdpActionKinds.Program && a.ProgramEnrolmentId != null).Select(a => a.ProgramEnrolmentId!.Value).ToList();
            var completed = await db.Assignments.AsNoTracking().Where(a => assignmentIds.Contains(a.Id) && a.Status == AssignmentStatuses.Completed)
                .ToDictionaryAsync(a => a.Id, a => a.CompletedOn, ct);
            var finished = await db.Enrolments.AsNoTracking().Where(e => enrolmentIds.Contains(e.Id) && e.Status == EnrolmentStatuses.Completed)
                .ToDictionaryAsync(e => e.Id, e => e.CompletedOn, ct);
            foreach (var a in actions.Where(a => a.IsOpen))
            {
                if (a.AssignmentId is { } aid && completed.TryGetValue(aid, out var on)) a.CompleteByLearning(on ?? today);
                else if (a.ProgramEnrolmentId is { } eid && finished.TryGetValue(eid, out var eon)) a.CompleteByLearning(eon ?? today);
            }
            foreach (var g in await db.IdpGoals.Where(g => g.IdpId == id).ToListAsync(ct))
            {
                var status = IdpRules.GoalStatus(g.Status, actions.Where(a => a.GoalId == g.Id).Select(a => a.Status).ToList());
                if (status != g.Status) g.SetStatus(status);
            }
            if (IdpRules.ReviewNoticeDue(p.NextReviewOn, today, noticeDays, p.ReviewNotifiedFor)) p.ReviewNotified(p.OwnerUserId, p.NextReviewOn!.Value);
        }
        if (!db.ChangeTracker.HasChanges()) return false;
        db.Touch(p);
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>
    /// Незавершена сесія: звільнені (дані Org є, активних відносин немає) — без оцінювання й без незаповнених анкет; підрозділ-знімок оцінюваного; дата минула —
    /// завершення; за <paramref name="remindDays"/> днів до кінця — <c>development.assessment-due</c> тим, хто не відповів.
    /// </summary>
    public async Task<bool> ReconcileAssessment(Guid id, DateOnly today, int remindDays, CancellationToken ct)
    {
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            if (!await AssessmentCloser.Lock(db, id, ct)) return false;
            var s = await db.AssessmentSessions.FirstAsync(x => x.Id == id, ct);
            if (!s.IsOpen) return false;
            var subjects = await db.AssessmentSubjects.Where(x => x.SessionId == id).ToListAsync(ct);
            var subjectIds = subjects.Select(x => x.Id).ToList();
            var raters = await db.AssessmentRaters.Where(r => subjectIds.Contains(r.SubjectId) && r.Status == AssessmentRaterStatuses.Invited).ToListAsync(ct);
            var placements = await people.Placements(subjects.Select(x => x.PersonId).Concat(raters.Select(r => r.PersonId)), ct);
            bool Left(Guid person) => placements.GetValueOrDefault(person) is { Active: false };
            var gone = subjects.Where(x => Left(x.PersonId)).ToList();
            var goneIds = gone.Select(x => x.Id).ToHashSet();
            foreach (var x in subjects.Where(x => !goneIds.Contains(x.Id)))
                if (placements.GetValueOrDefault(x.PersonId)?.DepartmentId is { } d && d != x.DepartmentId) x.SetDepartment(d);
            db.AssessmentRaters.RemoveRange(raters.Where(r => goneIds.Contains(r.SubjectId) || Left(r.PersonId)));
            db.AssessmentSubjects.RemoveRange(gone);
            if (s.IsActive && s.EndsOn >= today && s.EndsOn <= today.AddDays(remindDays) && s.RemindedFor != s.EndsOn)
            {
                var pending = raters.Where(r => !goneIds.Contains(r.SubjectId) && !Left(r.PersonId)).Select(r => r.PersonId);
                foreach (var user in (await people.Users(pending, ct)).Values.Distinct()) db.Publish(new AssessmentDue(id, user, s.EndsOn), time);
                s.Reminded();
            }
            var changed = db.ChangeTracker.HasChanges();
            var close = s.IsActive && s.EndsOn < today;
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            if (!close) return changed;
        }
        await assessments.Close(id, null, ct);
        return true;
    }

    /// <summary>Запис на програму: усі обов'язкові пройдено після старту — <c>completed</c>; особа вже не працює — <c>cancelled</c> (<c>employment_ended</c>).</summary>
    public async Task<bool> ReconcileEnrolment(Guid id, DateOnly today, CancellationToken ct)
    {
        var e = await db.Enrolments.FirstOrDefaultAsync(x => x.Id == id && x.Status == EnrolmentStatuses.Active, ct);
        if (e is null) return false;
        var pl = (await people.Placements([e.PersonId], ct)).GetValueOrDefault(e.PersonId);
        if (pl is { Active: false })
        {
            e.Cancel(time.GetUtcNow(), EnrolmentCancelReasons.EmploymentEnded, null);
        }
        else
        {
            var done = (await progress.Done([e], ct))[e.Id];
            if (!e.AllDone(done))
            {
                if (pl?.DepartmentId is not { } d || d == e.DepartmentId) return false;
                e.SetDepartment(d);
            }
            else e.Complete(today);
        }
        db.Touch(e);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> PurgeAssignments(List<Guid> ids, CancellationToken ct)
    {
        await RemoveAssignments(ids, ct);
        await db.SaveChangesAsync(ct);
        return true;
    }

    private async Task RemoveAssignments(List<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return;
        foreach (var chunk in ids.Chunk(500))
        {
            var c = chunk.ToList();
            db.ReminderSteps.RemoveRange(await db.ReminderSteps.Where(s => c.Contains(s.AssignmentId)).ToListAsync(ct));
            db.Assignments.RemoveRange(await db.Assignments.Where(a => c.Contains(a.Id)).ToListAsync(ct));
            db.Publish(new LearningPurged(c), time);
        }
    }

    /// <summary>
    /// Обміни, запити HR, проходи тригерів, архівні курси. Кожна категорія — власний <c>SaveChanges</c>: збій однієї (наприклад, зовнішній ключ) не
    /// зупиняє решту, наступний запуск спробує знову.
    /// </summary>
    public async Task<bool> PurgeMisc(DateTimeOffset now, CancellationToken ct)
    {
        var any = false;
        any |= await Purge("exchanges", async () =>
        {
            var cutoff = now.AddDays(-await settings.Get(DevelopmentSettings.ExchangeRetentionDays, DevelopmentSettings.DefaultExchangeRetentionDays, ct));
            db.Exchanges.RemoveRange(await db.Exchanges.Where(e => e.StartedAt < cutoff).Take(1000).ToListAsync(ct));
        }, ct);
        any |= await Purge("requests", async () =>
        {
            var cutoff = now.AddDays(-await settings.Get(DevelopmentSettings.RequestRetentionDays, DevelopmentSettings.DefaultRequestRetentionDays, ct));
            db.Requests.RemoveRange(await db.Requests.Where(r => r.Status != LearningRequestStatuses.New && r.HandledAt < cutoff && r.HrDoneAt != null).Take(1000).ToListAsync(ct));
        }, ct);
        any |= await Purge("courses", async () =>
        {
            var cutoff = now.AddDays(-await settings.Get(DevelopmentSettings.ArchivedCourseRetentionDays, DevelopmentSettings.DefaultArchivedCourseRetentionDays, ct));
            // Курс програми чи правила (навіть архівних) не видаляється: на нього посилаються program_course і assignment_rule.
            db.Courses.RemoveRange(await db.Courses.Where(c => c.Status == CourseStatuses.Archived && (c.UpdatedAt ?? c.CreatedAt) < cutoff
                                                               && !db.Assignments.Any(a => a.CourseId == c.Id) && !db.Completions.Any(x => x.CourseId == c.Id)
                                                               && !db.Batches.Any(b => b.CourseId == c.Id) && !db.ProgramCourses.Any(pc => pc.CourseId == c.Id)
                                                               && !db.Rules.Any(r => r.CourseId == c.Id) && !db.IdpActions.Any(a => a.CourseId == c.Id)).Take(1000).ToListAsync(ct));
        }, ct);
        any |= await Purge("event-reminders", async () =>
        {
            var cutoff = now.AddMonths(-13);
            db.EventReminders.RemoveRange(await db.EventReminders.Where(r => r.At < cutoff).OrderBy(r => r.At).Take(5000).ToListAsync(ct));
        }, ct);
        any |= await Purge("event-ratings", async () =>
        {
            var cutoff = now.AddYears(-DevelopmentSettings.RatingRetentionYears);
            db.EventRatings.RemoveRange(await db.EventRatings.Where(r => r.RatedAt < cutoff).OrderBy(r => r.RatedAt).Take(5000).ToListAsync(ct));
        }, ct);
        any |= await Purge("triggers", () => PurgeTriggers(now, ct), ct);
        any |= await Purge("reserve", async () =>
        {
            // Закриті номінації з переглядами (каскад) — 3 роки після закриття (припущення, Q-183).
            var cutoff = now.AddYears(-DevelopmentSettings.ClosedNominationRetentionYears);
            db.Nominations.RemoveRange(await db.Nominations.Where(n => n.Status != NominationStatuses.Active && n.ClosedAt != null && n.ClosedAt < cutoff).Take(1000).ToListAsync(ct));
        }, ct);
        any |= await Purge("assessments", async () =>
        {
            // Сесії з відповідями (каскад) — строк після закриття (припущення, Q-334); покинуті чернетки й сесії, які не закрито через вимкнений тогл, — після останнього дня.
            var years = await DevelopmentSettings.Bounded(settings, DevelopmentSettings.AssessmentRetentionYears, DevelopmentSettings.DefaultAssessmentRetentionYears, 1, 10, logger, ct);
            var cutoff = now.AddYears(-years);
            var lastDay = Kyiv.DateOf(cutoff);
            var old = await db.AssessmentSessions.Where(x => x.ClosedAt != null ? x.ClosedAt < cutoff : x.EndsOn < lastDay).Take(100).ToListAsync(ct);
            if (old.Count == 0) return;
            var ids = old.Select(x => x.Id).ToList();
            db.Publish(new AssessmentsPurged(ids, await db.AssessmentSubjects.Where(x => ids.Contains(x.SessionId)).Select(x => x.Id).ToListAsync(ct)), time);
            db.AssessmentSessions.RemoveRange(old);
        }, ct);
        return any;
    }

    /// <summary>
    /// Проходи, події й застосування тригерів (припущення, Q-183): оброблені події — після обробки; необроблені події невдалих і відкинутих проходів
    /// (рішення так і не ухвалили, прийом не вдалося застосувати) — після завершення проходу; проходи без подій — після завершення, крім утриманих.
    /// </summary>
    private async Task PurgeTriggers(DateTimeOffset now, CancellationToken ct)
    {
        var days = await DevelopmentSettings.Bounded(settings, DevelopmentSettings.TriggerRetentionDays, DevelopmentSettings.DefaultTriggerRetentionDays,
            DevelopmentSettings.MinTriggerRetentionDays, DevelopmentSettings.MaxTriggerRetentionDays, logger, ct);
        var cutoff = now.AddDays(-days);
        var oldEvents = await db.TriggerEvents.Where(e => (e.ProcessedAt != null && e.ProcessedAt < cutoff)
                                                          || (e.ProcessedAt == null && db.TriggerRuns.Any(r => r.Id == e.RunId && r.FinishedAt != null && r.FinishedAt < cutoff
                                                                  && (r.Status == TriggerRunStatuses.Failed || r.Status == TriggerRunStatuses.Discarded))))
            .Take(1000).ToListAsync(ct);
        var oldEventIds = oldEvents.Select(e => e.Id).ToList();
        db.RuleApplications.RemoveRange(await db.RuleApplications.Where(a => oldEventIds.Contains(a.TriggerEventId)).ToListAsync(ct));
        db.TriggerEvents.RemoveRange(oldEvents);
        db.TriggerRuns.RemoveRange(await db.TriggerRuns.Where(r => r.FinishedAt != null && r.FinishedAt < cutoff && r.Status != TriggerRunStatuses.Held
                                                                    && !db.TriggerEvents.Any(e => e.RunId == r.Id && !oldEventIds.Contains(e.Id))).Take(1000).ToListAsync(ct));
    }

    private async Task<bool> Purge(string category, Func<Task> collect, CancellationToken ct)
    {
        try
        {
            await collect();
            if (!db.ChangeTracker.HasChanges()) return false;
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Ретенція розвитку: категорію {Category} не очищено ({ErrorType}); наступний запуск спробує знову", category, ex.GetType().Name);
            db.ChangeTracker.Clear();
            return false;
        }
    }
}

/// <summary>Дані Org для звірки однієї номінації: місце резервіста, пари (посада, підрозділ), які він обіймає, місце наставника (null — немає даних).</summary>
internal sealed record NominationOrgFacts(
    Hrm.Modules.Org.Contracts.PersonPlacement? Person, IReadOnlySet<(Guid Position, Guid Department)> Held, Hrm.Modules.Org.Contracts.PersonPlacement? Mentor);
