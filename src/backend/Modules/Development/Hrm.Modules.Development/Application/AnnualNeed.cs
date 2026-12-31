using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Hrm.Modules.Development.Application;

/// <summary>
/// Зріз 3 (ТЗ 8, БВ-10), PR 2: розрахунок річної потреби. Для кожного обов'язкового виду бере активних працівників Org (основне місце, одна особа — один раз)
/// сторінками по 500, відбирає охоплених правилом виду й за останнім фактом проходження вирішує, чи потрібне навчання в році
/// (<see cref="NeedRules"/>). Результат — рядки «вид × підприємство» з кількостями й поіменна розгортка; ПІБ у <c>develop</c> не зберігаються.
/// </summary>
internal sealed class NeedCalculator(DevelopmentDbContext db, IEmploymentFacts facts, IMetricFacts org, TimeProvider time, ILogger<NeedCalculator> logger)
{
    private const int Page = 500;
    internal const int KeepPerYear = 3;

    private readonly record struct Key(Guid CourseId, Guid EnterpriseId);

    private sealed class Counter
    {
        public int Covered;
        public int Need;
    }

    /// <summary>Виконує розрахунок із черги (<c>running</c>). Повторний запуск після збою очищає частковий результат. Збій — статус <c>failed</c>, без часткових рядків.</summary>
    public async Task Run(Guid calcId, CancellationToken ct)
    {
        var calc = await db.NeedCalcs.FirstOrDefaultAsync(c => c.Id == calcId && c.Status == NeedCalcStatuses.Running, ct);
        if (calc is null) return;
        // Ліміт спроб і тайм-аут: розрахунок, який кілька разів не дійшов до кінця (воркер падав) чи висить понад годину, закриваємо як failed з причиною.
        if (calc.StaleReason(time.GetUtcNow()) is { } stale)
        {
            calc.Fail(time.GetUtcNow(), stale);
            db.Touch(calc);
            await db.SaveChangesAsync(ct);
            return;
        }
        calc.Begin(time.GetUtcNow());
        db.Touch(calc);
        await db.SaveChangesAsync(ct);
        var started = calc.StartedAt!.Value;
        try
        {
            await ClearResult(calcId, ct);
            await Compute(calc, started, ct);
            calc.Finish(time.GetUtcNow());
            db.Touch(calc);
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Розрахунок потреби {Key} не виконано ({ErrorType})", calcId, ex.GetType().Name);
            db.ChangeTracker.Clear();
            await ClearResult(calcId, ct);
            var failed = await db.NeedCalcs.FirstAsync(c => c.Id == calcId, ct);
            failed.Fail(time.GetUtcNow(), ex is TimeoutException ? NeedFailReasons.Timeout : NeedFailReasons.Error);
            db.Touch(failed);
            await db.SaveChangesAsync(ct);
            return;
        }
        await Prune(calc.Year, calc.CourseId, ct);
    }

    private async Task Compute(NeedCalc calc, DateTimeOffset started, CancellationToken ct)
    {
        var courses = await db.Courses.AsNoTracking()
            .Where(c => c.IsMandatory && c.Status == CourseStatuses.Active && (calc.CourseId == null || c.Id == calc.CourseId)).ToListAsync(ct);
        if (courses.Count == 0) return;
        var courseIds = courses.Select(c => c.Id).ToArray();
        var positions = (await org.ListPositions(ct)).ToDictionary(p => p.Id);
        var enterpriseOf = (await org.ListDepartments(ct)).ToDictionary(d => d.Id, d => d.EnterpriseId);
        var today = Kyiv.Today(time);
        var counters = new Dictionary<Key, Counter>();
        Guid? after = null;
        do
        {
            if (time.GetUtcNow() - started > NeedCalc.Timeout) throw new TimeoutException();
            var page = await facts.ListMainPlacements(after, Page, today, ct);
            after = page.LastPersonId;
            if (page.Items.Count == 0) continue;
            var personIds = page.Items.Select(i => i.PersonId).ToArray();
            var last = (await db.Completions.AsNoTracking().Where(c => courseIds.Contains(c.CourseId) && personIds.Contains(c.PersonId))
                    .GroupBy(c => new { c.CourseId, c.PersonId }).Select(g => new { g.Key.CourseId, g.Key.PersonId, On = g.Max(c => c.CompletedOn) }).ToListAsync(ct))
                .ToDictionary(x => (x.CourseId, x.PersonId), x => x.On);
            foreach (var p in page.Items)
            {
                if (!enterpriseOf.TryGetValue(p.DepartmentId, out var enterprise)) continue;
                positions.TryGetValue(p.PositionId, out var position);
                foreach (var course in courses)
                {
                    if (!NeedRules.Covered(course, p.PositionId, position?.Category ?? p.PositionCategory, position?.Function, enterprise)) continue;
                    var counter = counters.TryGetValue(new Key(course.Id, enterprise), out var c) ? c : counters[new Key(course.Id, enterprise)] = new Counter();
                    counter.Covered++;
                    var verdict = NeedRules.Verdict(course.PeriodicityMonths, last.TryGetValue((course.Id, p.PersonId), out var on) ? on : null, calc.Year);
                    if (!verdict.Needs) continue;
                    counter.Need++;
                    db.NeedPeople.Add(new NeedPerson(calc.Id, course.Id, p.PersonId, enterprise, p.DepartmentId, verdict.ValidUntil));
                }
            }
            await db.SaveChangesAsync(ct);
            foreach (var e in db.ChangeTracker.Entries().Where(e => e.Entity is NeedPerson).ToList()) e.State = EntityState.Detached;
        } while (after is not null);

        foreach (var (key, c) in counters)
            db.NeedRows.Add(new NeedRow(calc.Id, key.CourseId, key.EnterpriseId, c.Need, c.Covered, c.Covered - c.Need));
        await db.SaveChangesAsync(ct);
    }

    private async Task ClearResult(Guid calcId, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"delete from develop.need_person where calc_id = {calcId}", ct);
        await db.Database.ExecuteSqlAsync($"delete from develop.need_row where calc_id = {calcId}", ct);
    }

    /// <summary>У році лишається по <see cref="KeepPerYear"/> останніх розрахунків на ту саму область (усі види або один вид); решта (рядки й розгортка каскадом) видаляється.</summary>
    private async Task Prune(int year, Guid? courseId, CancellationToken ct)
    {
        var stale = await db.NeedCalcs.AsNoTracking()
            .Where(c => c.Year == year && c.CourseId == courseId && c.Status != NeedCalcStatuses.Running)
            .OrderByDescending(c => c.CalculatedAt).ThenByDescending(c => c.Id).Skip(KeepPerYear).Select(c => c.Id).ToArrayAsync(ct);
        if (stale.Length > 0) await db.Database.ExecuteSqlAsync($"delete from develop.need_calc where id = any({stale})", ct);
    }
}

/// <summary>Ендпоінти потреби: постановка розрахунку в чергу, список, підсумки за видом і підприємством, поіменна розгортка (лише <c>development.events.manage</c>).</summary>
internal sealed class AnnualNeed(
    DevelopmentDbContext db, LearningAccess access, IMetricFacts org, IEmployeeDirectory directory, IAccessLog accessLog, CursorProtector cursors, TimeProvider time)
{
    private sealed record PeopleCursor(Guid PersonId);

    private sealed record CourseInfo(Guid Id, string Title, int? PeriodicityMonths);

    public async Task<LearningNeedCalcDto> Request(LearningNeedBody body, CancellationToken ct)
    {
        var thisYear = Kyiv.Today(time).Year;
        if (body.Year < thisYear - 1 || body.Year > thisYear + 5)
            throw new AppException("year_invalid", $"Рік розрахунку — від {thisYear - 1} до {thisYear + 5}.");
        if (body.CourseId is { } courseId)
        {
            var course = await db.Courses.AsNoTracking().Where(c => c.Id == courseId).Select(c => new { c.IsMandatory, c.Status }).FirstOrDefaultAsync(ct)
                         ?? throw LearningAccess.CourseNotFound();
            if (!course.IsMandatory || course.Status != CourseStatuses.Active)
                throw new AppException("course_not_mandatory", "Потребу рахуємо лише для активних видів обов'язкового навчання.");
        }
        // Запит, що вже чекає або виконується, не дублюємо: повторне натискання повертає той самий розрахунок.
        var existing = await db.NeedCalcs.AsNoTracking().FirstOrDefaultAsync(c => c.Year == body.Year && c.CourseId == body.CourseId && c.Status == NeedCalcStatuses.Running, ct);
        if (existing is not null) return Dto(existing);
        var calc = NeedCalc.Request(body.Year, body.CourseId, access.Me);
        db.NeedCalcs.Add(calc);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Паралельний запит встиг раніше (унікальний індекс «один running на рік і вид»): віддаємо наявний.
            db.Entry(calc).State = EntityState.Detached;
            var winner = await db.NeedCalcs.AsNoTracking().FirstOrDefaultAsync(c => c.Year == body.Year && c.CourseId == body.CourseId && c.Status == NeedCalcStatuses.Running, ct);
            if (winner is not null) return Dto(winner);
            throw;
        }
        return Dto(calc);
    }

    public async Task<LearningNeedCalcListDto> List(int? year, CancellationToken ct)
    {
        var query = db.NeedCalcs.AsNoTracking().AsQueryable();
        if (year is { } y) query = query.Where(c => c.Year == y);
        var items = await query.OrderByDescending(c => c.CreatedAt).ThenByDescending(c => c.Id).Take(30).ToListAsync(ct);
        return new LearningNeedCalcListDto(items.Select(Dto).ToList());
    }

    public async Task<LearningNeedDto> Get(Guid calcId, CancellationToken ct)
    {
        var calc = await db.NeedCalcs.AsNoTracking().FirstOrDefaultAsync(c => c.Id == calcId, ct) ?? throw NotFound();
        var scope = await Scope(ct);
        var enterprises = (await org.ListEnterprises(ct)).ToDictionary(e => e.Id);
        var titles = await db.Courses.AsNoTracking().Select(c => new CourseInfo(c.Id, c.Title, c.PeriodicityMonths)).ToDictionaryAsync(c => c.Id, ct);
        List<LearningNeedRowDto> rows;
        if (scope.Unrestricted)
            rows = (await db.NeedRows.AsNoTracking().Where(r => r.CalcId == calcId).ToListAsync(ct))
                .Select(r => Row(r.CourseId, r.EnterpriseId, r.PeopleCount, r.CoveredCount, r.ValidCount, titles, enterprises)).ToList();
        else
        {
            // Область вужча за «все»: рахуємо з розгортки в межах області; охоплених і з чинним строком за межами області не показуємо.
            var ids = scope.DepartmentIds.ToList();
            rows = (await db.NeedPeople.AsNoTracking().Where(p => p.CalcId == calcId && ids.Contains(p.DepartmentId))
                    .GroupBy(p => new { p.CourseId, p.EnterpriseId }).Select(g => new { g.Key.CourseId, g.Key.EnterpriseId, Count = g.Count() }).ToListAsync(ct))
                .Select(r => Row(r.CourseId, r.EnterpriseId, r.Count, null, null, titles, enterprises)).ToList();
        }
        var enrolled = await Enrolled(calcId, scope, ct);
        rows = rows.Select(r => r with { EnrolledCount = enrolled.GetValueOrDefault((r.CourseId, r.EnterpriseId)) }).ToList();
        rows = rows.OrderBy(r => r.CourseTitle, StringComparer.CurrentCulture).ThenBy(r => r.EnterpriseName, StringComparer.CurrentCulture).ToList();
        return new LearningNeedDto(Dto(calc), rows, !scope.Unrestricted);
    }

    /// <summary>Скільки людей із потреби вже записано в заходи, що не завершились, — за видом і підприємством.</summary>
    private async Task<Dictionary<(Guid, Guid), int>> Enrolled(Guid calcId, DepartmentScope scope, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var ids = scope.DepartmentIds.ToList();
        var all = scope.Unrestricted;
        return (await db.NeedPeople.AsNoTracking().Where(p => p.CalcId == calcId && (all || ids.Contains(p.DepartmentId))
                && db.TrainingParticipants.Any(x => x.PersonId == p.PersonId && db.TrainingEvents.Any(e => e.Id == x.EventId && e.CourseId == p.CourseId && e.EndsAt >= now
                    && (e.Status == TrainingEventStatuses.Planned || e.Status == TrainingEventStatuses.InProgress))))
            .GroupBy(p => new { p.CourseId, p.EnterpriseId }).Select(g => new { g.Key.CourseId, g.Key.EnterpriseId, Count = g.Count() }).ToListAsync(ct))
            .ToDictionary(x => (x.CourseId, x.EnterpriseId), x => x.Count);
    }

    /// <summary>Поіменна розгортка: лише <c>development.events.manage</c> в області, кожен перегляд — у журнал доступу (кількість, без ПІБ).</summary>
    public async Task<LearningNeedPeoplePageDto> People(Guid calcId, Guid courseId, Guid? enterpriseId, string? cursor, int? limit, CancellationToken ct)
    {
        var calc = await db.NeedCalcs.AsNoTracking().FirstOrDefaultAsync(c => c.Id == calcId, ct) ?? throw NotFound();
        var scope = await access.EventsManage(ct);
        var take = Math.Clamp(limit ?? 50, 1, 200);
        var query = db.NeedPeople.AsNoTracking().Where(p => p.CalcId == calcId && p.CourseId == courseId);
        if (enterpriseId is { } e) query = query.Where(p => p.EnterpriseId == e);
        if (!scope.Unrestricted)
        {
            var ids = scope.DepartmentIds.ToList();
            query = query.Where(p => ids.Contains(p.DepartmentId));
        }
        if (cursors.Unprotect<PeopleCursor>(cursor) is { } cur) query = query.Where(p => p.PersonId.CompareTo(cur.PersonId) > 0);
        var rows = await query.OrderBy(p => p.PersonId).Take(take + 1).ToListAsync(ct);
        var page = rows.Take(take).ToList();
        var cards = (await directory.GetCards(page.Select(p => p.PersonId).ToArray(), ct)).ToDictionary(c => c.PersonId);
        var departments = (await org.ListDepartments(ct)).ToDictionary(d => d.Id, d => d.Name);
        var today = Kyiv.Today(time);
        var items = page.Select(p =>
        {
            cards.TryGetValue(p.PersonId, out var card);
            var reason = p.ValidUntil is not { } until ? NeedReasons.Never : until < today ? NeedReasons.Expired : NeedReasons.Expiring;
            return new LearningNeedPersonDto(p.PersonId, card?.FullName ?? "—", departments.GetValueOrDefault(p.DepartmentId), card?.PositionName, p.ValidUntil, reason);
        }).ToList();
        if (items.Count > 0)
            await accessLog.RecordMany("need_person", items.Select(i => i.PersonId).ToArray(), AccessActions.View, $"year={calc.Year};count={items.Count}", ct);
        return new LearningNeedPeoplePageDto(items, rows.Count > take ? cursors.Protect(new PeopleCursor(page[^1].PersonId)) : null);
    }

    private Task<DepartmentScope> Scope(CancellationToken ct) => access.Has(DevelopmentPermissionCodes.EventsManage) ? access.EventsManage(ct) : access.EventsReport(ct);

    private static NotFoundException NotFound() => new("need_calc_not_found", "Розрахунок потреби не знайдено.");

    private static LearningNeedCalcDto Dto(NeedCalc c) => new(c.Id, c.Year, c.CourseId, c.Status, c.CreatedAt, c.CalculatedAt, c.FailReason);

    private static LearningNeedRowDto Row(Guid courseId, Guid enterpriseId, int people, int? covered, int? valid, IReadOnlyDictionary<Guid, CourseInfo> titles, IReadOnlyDictionary<Guid, MetricEnterprise> enterprises)
    {
        var course = titles.GetValueOrDefault(courseId);
        var enterprise = enterprises.GetValueOrDefault(enterpriseId);
        return new LearningNeedRowDto(courseId, course?.Title ?? "—", course?.PeriodicityMonths, enterpriseId, enterprise?.Name ?? "—", enterprise?.Cluster, people, covered, valid);
    }
}

public static class NeedReasons
{
    /// <summary>Факту проходження немає.</summary>
    public const string Never = "never";

    /// <summary>Строк останнього факту вже минув.</summary>
    public const string Expired = "expired";

    /// <summary>Строк спливе до кінця року.</summary>
    public const string Expiring = "expiring";
}

public sealed record LearningNeedBody(int Year, Guid? CourseId);

/// <summary><c>Status</c>: <c>running</c> (у черзі або рахується), <c>done</c>, <c>failed</c>. <c>CalculatedAt</c> — коли завершено; <c>FailReason</c> при <c>failed</c>: error, timeout, attempts_exceeded.</summary>
public sealed record LearningNeedCalcDto(Guid Id, int Year, Guid? CourseId, string Status, DateTimeOffset RequestedAt, DateTimeOffset? CalculatedAt, string? FailReason);

public sealed record LearningNeedCalcListDto(IReadOnlyList<LearningNeedCalcDto> Items);

/// <summary>
/// Рядок «вид × підприємство». <c>PeopleCount</c> — потребують навчання; <c>CoveredCount</c>/<c>ValidCount</c> — охоплені правилом / з чинним до кінця року строком
/// (null, якщо область користувача вужча за «все»). <c>Cluster</c> — кластер підприємства: на момент перегляду (Q-291); null — «не визначено».
/// </summary>
public sealed record LearningNeedRowDto(
    Guid CourseId, string CourseTitle, int? PeriodicityMonths, Guid EnterpriseId, string EnterpriseName, string? Cluster, int PeopleCount, int? CoveredCount, int? ValidCount)
{
    /// <summary>Із тих, хто потребує: уже записані в майбутню групу цього виду. Решта (<c>PeopleCount − EnrolledCount</c>) ще без групи.</summary>
    public int EnrolledCount { get; init; }
}

/// <summary><c>Partial</c> — область вужча за «все»: рядки пораховані лише за підрозділами області.</summary>
public sealed record LearningNeedDto(LearningNeedCalcDto Calc, IReadOnlyList<LearningNeedRowDto> Rows, bool Partial);

/// <summary><c>Reason</c>: <c>never</c> (факту немає), <c>expired</c> (строк минув), <c>expiring</c> (спливе в році).</summary>
public sealed record LearningNeedPersonDto(Guid PersonId, string FullName, string? DepartmentName, string? PositionName, DateOnly? ValidUntil, string Reason);

public sealed record LearningNeedPeoplePageDto(IReadOnlyList<LearningNeedPersonDto> Items, string? NextCursor);
