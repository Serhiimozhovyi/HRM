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
    DevelopmentDbContext db, IEmployeeDirectory people, ISettings settings, IConfiguration configuration, TimeProvider time)
{
    public async Task<LmsApplyReport> Apply(string adapter, LmsBatch batch, LmsApplyOptions options, CancellationToken ct)
    {
        var source = LmsAdapters.Source(configuration);
        var maxRows = Math.Clamp(await settings.Get(DevelopmentSettings.ArchiveMaxRows, DevelopmentSettings.DefaultArchiveMaxRows, ct), 0, 1_000_000);
        var maxPercent = Math.Clamp(await settings.Get(DevelopmentSettings.ArchiveMaxPercent, DevelopmentSettings.DefaultArchiveMaxPercent, ct), 0, 100);
        var completionSource = adapter == LmsAdapters.Manual ? CompletionSources.Import : CompletionSources.Lms;

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var lockKey = "develop.lms:" + source;
            await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtext({lockKey}))", ct);

            var now = time.GetUtcNow();
            var exchange = new LmsExchange(adapter, source, options.Kind, now, options.ByUserId, options.DryRun);
            var errors = new List<LmsRowError>(batch.Errors);
            int created = 0, updated = 0, archived = 0, restored = 0, unchanged = 0;

            var courses = await db.Courses.Where(c => c.Source == source).ToListAsync(ct);
            var byRef = courses.Where(c => c.ExtRef != null).ToDictionary(c => c.ExtRef!, StringComparer.Ordinal);

            if (batch.Courses is { } rows)
            {
                var inSnapshot = new HashSet<string>(StringComparer.Ordinal);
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
                    await tx.RollbackAsync(ct);
                    db.ChangeTracker.Clear();
                    return new LmsApplyReport(exchange.Id, source, adapter, options.DryRun, 0, 0, 0, 0, errors.Count, 0, true, errors);
                }
                foreach (var c in toArchive) c.Archive(now);
                archived = toArchive.Count;
            }

            if (batch.Completions is { } completions)
            {
                await db.SaveChangesAsync(ct);
                (var c, var u, var rejected) = await ApplyCompletions(exchange, source, byRef, completions, completionSource, now, errors, ct);
                created += c;
                updated += u;
            }

            exchange.Finish(time.GetUtcNow(), created, updated, archived, restored, errors.Count, errors.Select(e => (object)new { sheet = e.Sheet, row = e.Row, code = e.Code }));
            db.Exchanges.Add(exchange);
            await db.SaveChangesAsync(ct);
            if (options.DryRun) await tx.RollbackAsync(ct);
            else await tx.CommitAsync(ct);
            db.ChangeTracker.Clear();
            return new LmsApplyReport(exchange.Id, source, adapter, options.DryRun, created, updated, archived, restored, errors.Count, unchanged, false, errors);
        });
    }

    private async Task<(int Created, int Updated, int Rejected)> ApplyCompletions(
        LmsExchange exchange, string source, Dictionary<string, Course> byRef, IReadOnlyList<LmsCompletionRow> rows, string completionSource, DateTimeOffset now,
        List<LmsRowError> errors, CancellationToken ct)
    {
        var match = LmsAdapters.UserMatch(configuration);
        var personSource = LmsAdapters.PersonSource(configuration);
        var keys = rows.Select(r => r.Learner).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var personByKey = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        foreach (var chunk in keys.Chunk(1000))
        {
            if (match == "email")
                foreach (var p in await people.FindPersonsByEmail(chunk, ct)) personByKey[p.Email] = p.PersonId;
            else
                foreach (var p in await people.FindPersonsByExtRef(personSource, chunk, ct)) personByKey[p.ExtRef] = p.PersonId;
        }

        var resolved = new List<(LmsCompletionRow Row, Course Course, Guid PersonId)>();
        foreach (var row in rows)
        {
            if (!byRef.TryGetValue(row.CourseExtRef, out var course)) { errors.Add(new LmsRowError(LmsFiles.CompletionsSheet, row.Row, LmsErrorCodes.CourseNotFound)); continue; }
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
                if (found.Source == CompletionSources.Manual && found.LmsConfirmedAt is null)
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
}
