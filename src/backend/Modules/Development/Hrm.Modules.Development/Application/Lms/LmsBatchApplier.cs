using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Development.Application;

public sealed record LmsApplyOptions(bool DryRun = false, bool ConfirmArchive = false, Guid? ByUserId = null, string Kind = ExchangeKinds.Import);

/// <summary>Результат застосування: лише кількості й коди (значень полів немає).</summary>
public sealed record LmsApplyReport(
    Guid ExchangeId, string Source, string Adapter, bool DryRun, int Created, int Updated, int Archived, int Restored, int Rejected, int Unchanged, bool ConfirmationRequired,
    IReadOnlyList<LmsRowError> Errors);

/// <summary>
/// Єдиний записувач каталогу й проходжень LMS (файл, заглушка, пізніше openLMS): одна транзакція, один <c>lms_exchange</c>. Аркуш курсів — повний знімок:
/// курс, якого немає, архівується (призначення лишаються); масове архівування без <c>confirmArchive</c> нічого не змінює й повертає звіт із
/// <c>ConfirmationRequired</c>. Проходження лише додаються, повторне завантаження не дублює. Пробний запуск виконує все й відкочує.
/// </summary>
internal sealed class LmsBatchApplier(
    DevelopmentDbContext db, IEmployeeDirectory people, IEmploymentFacts facts, ISettings settings, IConfiguration configuration, TimeProvider time)
{
    public async Task<LmsApplyReport> Apply(string adapter, LmsBatch batch, LmsApplyOptions options, CancellationToken ct)
    {
        // Порожній знімок курсів заархівував би весь каталог: такий аркуш не застосовуємо (файл перевіряє це раніше, тут — для адаптерів).
        if (batch.Courses is { Count: 0 })
            throw new Hrm.Platform.Domain.AppException("lms_import_no_valid_courses", "У знімку курсів немає жодного правильного рядка: його не застосовано (інакше було б заархівовано весь каталог).", 400);
        var source = LmsAdapters.Source(configuration);
        var maxRows = Math.Clamp(await settings.Get(DevelopmentSettings.ArchiveMaxRows, DevelopmentSettings.DefaultArchiveMaxRows, ct), 0, 1_000_000);
        var maxPercent = Math.Clamp(await settings.Get(DevelopmentSettings.ArchiveMaxPercent, DevelopmentSettings.DefaultArchiveMaxPercent, ct), 0, 100);
        // Файл (адаптер manual) — «import», заглушка й справжня LMS — «lms» (TDD, «Зміни після рев'ю», b).
        var completionSource = adapter == LmsAdapters.Manual ? CompletionSources.Import : CompletionSources.Lms;

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            var now = time.GetUtcNow();
            var exchange = new LmsExchange(adapter, source, options.Kind, now, options.ByUserId, options.DryRun);
            var errors = new List<LmsRowError>(batch.Errors);
            int created = 0, updated = 0, archived = 0, restored = 0, unchanged = 0;
            var refused = false;

            await using (var tx = await db.Database.BeginTransactionAsync(ct))
            {
                var lockKey = "develop.lms:" + source;
                await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtext({lockKey}))", ct);

                var courses = await db.Courses.Where(c => c.Source == source).ToListAsync(ct);
                var byRef = courses.Where(c => c.ExtRef != null).ToDictionary(c => c.ExtRef!, StringComparer.Ordinal);

                if (batch.Courses is { } rows)
                {
                    // Рядок із помилкою, але з кодом курсу, — курс у знімку є: не архівуємо й не змінюємо.
                    var inSnapshot = new HashSet<string>(batch.RejectedCourseRefs ?? new HashSet<string>(), StringComparer.Ordinal);
                    var toArchive = new List<Course>();
                    foreach (var row in rows)
                    {
                        inSnapshot.Add(row.ExtRef);
                        if (!byRef.TryGetValue(row.ExtRef, out var course))
                        {
                            course = Course.FromLms(source, row.ExtRef, row.Title, row.Direction, row.Format, row.Hours, row.Url, row.Active, now);
                            db.Courses.Add(course);
                            byRef[row.ExtRef] = course;
                            created++;
                            continue;
                        }
                        var changed = course.ApplySnapshot(row.Title, row.Direction, row.Format, row.Hours, row.Url, !row.DirectionGiven, now);
                        if (!row.Active)
                        {
                            if (course.Status == CourseStatuses.Active) toArchive.Add(course);
                        }
                        else if (course.Status == CourseStatuses.Archived && course.ArchivedFromSourceAt is not null)
                        {
                            course.Restore();
                            restored++;
                            continue;
                        }
                        if (changed) updated++;
                        else unchanged++;
                    }
                    toArchive.AddRange(courses.Where(c => c.ExtRef != null && c.Status == CourseStatuses.Active && !inSnapshot.Contains(c.ExtRef) && !toArchive.Contains(c)));
                    var live = courses.Count(c => c.Status == CourseStatuses.Active);
                    if (toArchive.Count > 0 && ArchiveThreshold.NeedsConfirmation(toArchive.Count, live, maxRows, maxPercent) && !options.ConfirmArchive)
                    {
                        refused = true;
                        archived = toArchive.Count;
                    }
                    else
                    {
                        foreach (var c in toArchive) c.Archive(now);
                        archived = toArchive.Count;
                    }
                }

                if (!refused && batch.Completions is { } completions)
                {
                    await db.SaveChangesAsync(ct);
                    (var c, var u, _) = await ApplyCompletions(exchange, source, byRef, completions, completionSource, now, errors, ct);
                    created += c;
                    updated += u;
                }

                if (refused || options.DryRun)
                {
                    await tx.RollbackAsync(ct);
                }
                else
                {
                    Finish(exchange, ExchangeStatuses.Done, created, updated, archived, restored, errors);
                    db.Exchanges.Add(exchange);
                    await db.SaveChangesAsync(ct);
                    await tx.CommitAsync(ct);
                }
            }

            if (refused || options.DryRun)
            {
                // Пробний запуск і відмова теж лишають запис у журналі обмінів: поза відкоченою транзакцією, без змін каталогу й проходжень.
                db.ChangeTracker.Clear();
                if (refused) errors.Add(new LmsRowError(LmsFiles.CoursesSheet, 0, ConfirmationRequiredCode));
                Finish(exchange, refused ? ExchangeStatuses.Refused : ExchangeStatuses.DryRun, refused ? 0 : created, refused ? 0 : updated, archived, refused ? 0 : restored, errors);
                db.Exchanges.Add(exchange);
                await db.SaveChangesAsync(ct);
                if (refused) errors.RemoveAt(errors.Count - 1);
            }
            db.ChangeTracker.Clear();
            return refused
                ? new LmsApplyReport(exchange.Id, source, adapter, options.DryRun, 0, 0, 0, 0, errors.Count, 0, true, errors)
                : new LmsApplyReport(exchange.Id, source, adapter, options.DryRun, created, updated, archived, restored, errors.Count, unchanged, false, errors);
        });
    }

    /// <summary>Код рядка журналу обміну, що чекає підтвердження архівування (вхідна дія <c>development.lms-attention</c>).</summary>
    public const string ConfirmationRequiredCode = "confirmation_required";

    private void Finish(LmsExchange exchange, string status, int created, int updated, int archived, int restored, List<LmsRowError> errors)
    {
        exchange.Finish(time.GetUtcNow(), created, updated, archived, restored, errors.Count, errors.Select(e => (object)new { sheet = e.Sheet, row = e.Row, code = e.Code }));
        exchange.SetStatus(status);
    }

    private async Task<(int Created, int Updated, int Rejected)> ApplyCompletions(
        LmsExchange exchange, string source, Dictionary<string, Course> byRef, IReadOnlyList<LmsCompletionRow> rows, string completionSource, DateTimeOffset now,
        List<LmsRowError> errors, CancellationToken ct)
    {
        var match = LmsAdapters.UserMatch(configuration);
        var personSource = LmsAdapters.PersonSource(configuration);
        var keys = rows.Select(r => r.Learner).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var candidates = new Dictionary<string, HashSet<Guid>>(StringComparer.OrdinalIgnoreCase);
        void Add(string key, Guid person)
        {
            if (!candidates.TryGetValue(key, out var set)) candidates[key] = set = [];
            set.Add(person);
        }
        foreach (var chunk in keys.Chunk(1000))
        {
            if (match == "email")
                foreach (var p in await people.FindPersonsByEmail(chunk, ct)) Add(p.Email, p.PersonId);
            else
                foreach (var p in await people.FindPersonsByExtRef(personSource, chunk, ct)) Add(p.ExtRef, p.PersonId);
        }
        var (personByKey, ambiguous) = await Resolve(candidates, ct);

        var resolved = new List<(LmsCompletionRow Row, Course Course, Guid PersonId)>();
        foreach (var row in rows)
        {
            if (!byRef.TryGetValue(row.CourseExtRef, out var course)) { errors.Add(new LmsRowError(LmsFiles.CompletionsSheet, row.Row, LmsErrorCodes.CourseNotFound)); continue; }
            if (ambiguous.Contains(row.Learner)) { errors.Add(new LmsRowError(LmsFiles.CompletionsSheet, row.Row, LmsErrorCodes.LearnerAmbiguous)); continue; }
            if (!personByKey.TryGetValue(row.Learner, out var personId)) { errors.Add(new LmsRowError(LmsFiles.CompletionsSheet, row.Row, LmsErrorCodes.LearnerNotMatched)); continue; }
            resolved.Add((row, course, personId));
        }
        if (resolved.Count == 0) return (0, 0, errors.Count);

        // Зв'язок учня (ключ — лише для відправки в LMS): оновлюється, якщо змінився.
        var personIds = resolved.Select(r => r.PersonId).Distinct().ToList();
        var links = new Dictionary<Guid, LearnerLink>();
        foreach (var chunk in personIds.Chunk(1000))
            foreach (var l in await db.LearnerLinks.Where(l => l.Source == source && chunk.Contains(l.PersonId)).ToListAsync(ct)) links[l.PersonId] = l;
        foreach (var r in resolved)
        {
            if (links.TryGetValue(r.PersonId, out var link)) { if (!string.Equals(link.LearnerKey, r.Row.Learner, StringComparison.Ordinal)) link.Update(r.Row.Learner, match, now); }
            else db.LearnerLinks.Add(links[r.PersonId] = new LearnerLink(r.PersonId, source, r.Row.Learner, match, now));
        }

        var courseIds = resolved.Select(r => r.Course.Id).Distinct().ToList();
        var existing = new Dictionary<(Guid, Guid, DateOnly), Completion>();
        var assignments = new Dictionary<(Guid, Guid), Assignment>();
        foreach (var chunk in personIds.Chunk(500))
        {
            foreach (var c in await db.Completions.Where(c => chunk.Contains(c.PersonId) && courseIds.Contains(c.CourseId)).ToListAsync(ct))
                existing[(c.CourseId, c.PersonId, c.CompletedOn)] = c;
            foreach (var a in await db.Assignments.Where(a => chunk.Contains(a.PersonId) && courseIds.Contains(a.CourseId) && (a.Status == AssignmentStatuses.Assigned || a.Status == AssignmentStatuses.InProgress)).ToListAsync(ct))
                assignments[(a.CourseId, a.PersonId)] = a;
        }

        int created = 0, updated = 0;
        foreach (var (row, course, personId) in resolved)
        {
            var key = (course.Id, personId, row.CompletedOn);
            if (existing.TryGetValue(key, out var found))
            {
                if (found.Source is CompletionSources.Manual or CompletionSources.Event && found.LmsConfirmedAt is null)
                {
                    found.ConfirmByLms(now, row.Score, row.Hours);
                    updated++;
                }
                continue;
            }
            var completion = new Completion(Guid.CreateVersion7(), course.Id, personId, row.CompletedOn, row.Score, row.Hours ?? course.Hours, completionSource, exchange.Id, null, "");
            db.Completions.Add(completion);
            existing[key] = completion;
            created++;
            if (assignments.TryGetValue((course.Id, personId), out var assignment) && assignment.IsActive
                && AssignmentRules.CompletionCloses(Kyiv.DateOf(assignment.AssignedAt), row.CompletedOn))
            {
                assignment.Complete(row.CompletedOn, completionSource, completion.Id);
                assignments.Remove((course.Id, personId));
            }
        }
        return (created, updated, errors.Count);
    }

    /// <summary>
    /// Ключ учня, що відповідає кільком особам (той самий email у двох картках Org): береться єдина особа з активними трудовими відносинами; якщо таких
    /// немає або кілька — ключ неоднозначний (<c>learner_ambiguous</c>), проходження не зберігається. Останній збіг більше не «виграє».
    /// </summary>
    private async Task<(Dictionary<string, Guid> ByKey, HashSet<string> Ambiguous)> Resolve(Dictionary<string, HashSet<Guid>> candidates, CancellationToken ct)
    {
        var byKey = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        var ambiguous = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var multi = candidates.Where(kv => kv.Value.Count > 1).ToList();
        var active = new HashSet<Guid>();
        if (multi.Count > 0)
        {
            var today = Kyiv.Today(time);
            foreach (var chunk in multi.SelectMany(kv => kv.Value).Distinct().Chunk(500))
                foreach (var p in await facts.GetPlacements(chunk, today, ct))
                    if (p.Active) active.Add(p.PersonId);
        }
        foreach (var (key, persons) in candidates)
        {
            if (persons.Count == 1) { byKey[key] = persons.First(); continue; }
            var live = persons.Where(active.Contains).ToList();
            if (live.Count == 1) byKey[key] = live[0];
            else ambiguous.Add(key);
        }
        return (byKey, ambiguous);
    }
}
