using System.Text;
using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.Compensation.Contracts;
using Hrm.Modules.Compensation.Domain;
using Hrm.Modules.Compensation.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Compensation.Application;

/// <summary>Складова повідомлення: стаття (<see cref="RewardArticles"/>), назва й сума за рік, грн до вирахування податків.</summary>
public sealed record RewardPartDto(string Article, [property: Sensitive] string Name, [property: Sensitive] decimal Amount)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Article = ").Append(Article);
        return true;
    }
}

public sealed record RewardRowDto(
    Guid EmploymentId, [property: Sensitive] string FullName, string DepartmentName, string PositionName, DateTimeOffset? SentAt, DateTimeOffset? OpenedAt)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("EmploymentId = ").Append(EmploymentId);
        return true;
    }
}

public sealed record RewardRowPage(int Year, IReadOnlyList<RewardRowDto> Items, string? NextCursor);

/// <summary>
/// Цифри повідомлення. <c>salaryTotal</c> — сума окладів за <c>months</c> місяців, а не виплачене; <c>courses</c> і <c>learningMinutes</c> null — навчання
/// невідоме; <c>parts</c> — премії, страхування й пільги з файлу C&amp;B;
/// <c>missing</c> — статті, за якими даних про людину немає (bonus, insurance, benefit). Усі суми до вирахування податків.
/// </summary>
public sealed record RewardFiguresDto(
    [property: Sensitive] decimal? MonthlySalary, [property: Sensitive] decimal? SalaryTotal, int Months, int? Courses, int? LearningMinutes,
    IReadOnlyList<RewardPartDto> Parts, IReadOnlyList<string> Missing)
{
    public static RewardFiguresDto From(RewardFigures f) => new(f.MonthlySalary, f.SalaryTotal, f.Months, f.Courses, f.LearningMinutes,
        f.Parts.Select(p => new RewardPartDto(p.Article, p.Name, p.Amount)).ToList(), RewardArticles.All.Except(f.Parts.Select(p => p.Article)).ToList());

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Months = ").Append(Months);
        return true;
    }
}

/// <summary>Перегляд C&amp;B: що отримає працівник за нинішніми даними (<c>current</c>) і що вже надіслано (<c>sent</c>, null — ще ні).</summary>
public sealed record RewardPreviewDto(RewardRowDto Employee, int Year, RewardFiguresDto Current, RewardFiguresDto? Sent);

/// <summary>Пошук за ПІБ — у тілі запиту: імена не потрапляють в адресу й журнали проксі.</summary>
public sealed record SearchRewardsRequest(int Year, [property: Sensitive] string? Query);

public sealed record SendRewardsRequest(int Year, IReadOnlyList<Guid>? EmploymentIds);

/// <summary>Скільки надіслано й скільки пропущено, бо за рік немає окладу.</summary>
public sealed record SendRewardsResult(int Sent, int Skipped);

public sealed record MyRewardDto(Guid Id, int Year, DateTimeOffset SentAt, DateTimeOffset? OpenedAt);

public sealed record MyRewardDetailsDto(Guid Id, int Year, string PositionName, string DepartmentName, DateTimeOffset SentAt, RewardFiguresDto Figures);

/// <summary>
/// «Ваша загальна винагорода» (БВ-10). C&amp;B дивиться й надсилає в області <c>comp.salary.read</c> (той самий поіменний оклад, що й у списку «нижче діапазону»;
/// кожен показ — у журналі доступу до відповіді). Працівник бачить лише надіслане саме йому.
/// </summary>
internal sealed class Rewards(
    CompensationDbContext db, ICurrentUser user, IDataScope dataScope, IOrgDirectory org, IEmployeeDirectory employees, IAccessLog accessLog, TimeProvider time,
    IEnumerable<ILearningYearSource> learning)
{
    public const int MaxSend = 200;

    private static NotFoundException NotFound() => new("reward_not_found", "Повідомлення про винагороду не знайдено.");

    private DateOnly Today => Kyiv.Today(time);

    /// <summary>Останній місяць року на кожні трудові відносини: він задає підрозділ, за яким перевіряється область.</summary>
    private IQueryable<SalaryMonth> LastMonths(int year)
    {
        if (year < 2000 || year > Today.Year) throw new AppException("validation", "Рік має бути не пізніше поточного.", StatusCodes.Status422UnprocessableEntity);
        DateOnly from = new(year, 1, 1), to = new(year, 12, 1);
        return db.SalaryMonths.AsNoTracking().Where(s => s.Month >= from && s.Month <= to
            && !db.SalaryMonths.Any(n => n.EmploymentId == s.EmploymentId && n.Month > s.Month && n.Month <= to));
    }

    public async Task<RewardRowPage> List(int year, Guid? departmentId, string? state, string? cursor, int? limit, CancellationToken ct)
    {
        if (state is not (null or "" or "sent" or "unsent")) throw new AppException("validation", "Стан має бути sent або unsent.", StatusCodes.Status422UnprocessableEntity);
        var take = Math.Clamp(limit ?? 50, 1, MaxSend);
        var scope = await dataScope.DepartmentIds(CompensationPermissionCodes.SalaryRead, ct);
        IReadOnlyCollection<Guid>? departments = scope.Unrestricted ? null : scope.DepartmentIds;
        if (departmentId is { } d)
        {
            if (!scope.Allows(d) || !await org.DepartmentExists(d, ct)) throw new NotFoundException(CompErrors.DepartmentNotFound, "Підрозділ не знайдено.");
            departments = (await org.GetSubtree(d, ct)).Where(scope.Allows).ToList();
        }
        var query = LastMonths(year);
        if (departments is not null)
        {
            var ids = departments.ToList();
            query = query.Where(s => ids.Contains(s.DepartmentId));
        }
        if (state == "sent") query = query.Where(s => db.RewardStatements.Any(r => r.EmploymentId == s.EmploymentId && r.Year == year));
        if (state == "unsent") query = query.Where(s => !db.RewardStatements.Any(r => r.EmploymentId == s.EmploymentId && r.Year == year));
        if (cursor is not null)
        {
            var (_, after) = Cursors.Read(cursor);
            query = query.Where(s => s.EmploymentId.CompareTo(after) > 0);
        }
        var rows = await query.OrderBy(s => s.EmploymentId).Take(take + 1).ToListAsync(ct);
        var page = rows.Take(take).ToList();
        await accessLog.RecordMany("comp_reward", page.Count > 0 ? page.Select(r => r.EmploymentId).ToList() : [Guid.Empty], AccessActions.List,
            $"year={year};departmentId={departmentId};state={state};count={page.Count}", ct);
        return new RewardRowPage(year, await Rows(page, year, ct), rows.Count > take ? Cursors.Write(DateTimeOffset.UnixEpoch, page[^1].EmploymentId) : null);
    }

    /// <summary>До 50 працівників за частиною ПІБ, чиє нинішнє місце — в області.</summary>
    public async Task<RewardRowPage> Search(SearchRewardsRequest request, CancellationToken ct)
    {
        var text = request.Query?.Trim() ?? "";
        if (text.Length is < 2 or > 100) throw new AppException("validation", "Введіть від 2 до 100 символів ПІБ.", StatusCodes.Status422UnprocessableEntity);
        var scope = await dataScope.DepartmentIds(CompensationPermissionCodes.SalaryRead, ct);
        var hits = await employees.SearchInDepartments(text, scope.Unrestricted ? null : scope.DepartmentIds.ToList(), Today, 50, ct);
        var people = hits.Select(h => h.PersonId).ToList();
        var rows = (await LastMonths(request.Year).Where(s => people.Contains(s.PersonId)).OrderBy(s => s.EmploymentId).ToListAsync(ct)).Where(s => scope.Allows(s.DepartmentId)).ToList();
        await accessLog.RecordMany("comp_reward", rows.Count > 0 ? rows.Select(r => r.EmploymentId).ToList() : [Guid.Empty], AccessActions.List,
            $"search;year={request.Year};count={rows.Count}", ct);
        return new RewardRowPage(request.Year, await Rows(rows, request.Year, ct), null);
    }

    public async Task<RewardPreviewDto> Preview(Guid employmentId, int year, CancellationToken ct)
    {
        var last = await InScope([employmentId], year, ct);
        await accessLog.RecordMany("comp_reward", [employmentId], AccessActions.View, $"year={year}", ct);
        var figures = (await Figures(last, year, ct))[employmentId];
        var sent = await db.RewardStatements.AsNoTracking().FirstOrDefaultAsync(r => r.EmploymentId == employmentId && r.Year == year, ct);
        return new RewardPreviewDto((await Rows(last, year, ct))[0], year, RewardFiguresDto.From(figures), sent is null ? null : RewardFiguresDto.From(sent.Figures));
    }

    /// <summary>Надсилає (чи оновлює надіслане) вказаним: хоч один поза областю — 404 і нікому не надіслано.</summary>
    public async Task<SendRewardsResult> Send(SendRewardsRequest request, CancellationToken ct)
    {
        var ids = (request.EmploymentIds ?? []).Distinct().ToList();
        if (ids.Count is 0 or > MaxSend) throw new AppException("validation", $"Виберіть від 1 до {MaxSend} працівників.", StatusCodes.Status422UnprocessableEntity);
        var by = user.UserId ?? throw new ForbiddenException();
        var last = await InScope(ids, request.Year, ct);
        await accessLog.RecordMany("comp_reward", ids, AccessActions.View, $"send;year={request.Year}", ct);
        var figures = await Figures(last, request.Year, ct);
        var existing = await db.RewardStatements.Where(r => ids.Contains(r.EmploymentId) && r.Year == request.Year).ToDictionaryAsync(r => r.EmploymentId, ct);
        var sent = 0;
        foreach (var row in last)
        {
            var f = figures[row.EmploymentId];
            if (f.Months == 0) continue;
            if (!existing.TryGetValue(row.EmploymentId, out var statement))
                db.RewardStatements.Add(statement = new RewardStatement(row.EmploymentId, row.PersonId, request.Year));
            statement.Send(f, row.DepartmentId, by, time.GetUtcNow());
            sent++;
        }
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            throw new AppException("reward_conflict", "Комусь із вибраних щойно надіслала інша людина. Оновіть список.", StatusCodes.Status409Conflict);
        }
        return new SendRewardsResult(sent, last.Count - sent);
    }

    public async Task<IReadOnlyList<MyRewardDto>> Mine(CancellationToken ct) =>
        user.EmployeeId is not { } me ? [] : await db.RewardStatements.AsNoTracking().Where(r => r.PersonId == me)
            .OrderByDescending(r => r.Year).ThenBy(r => r.Id).Select(r => new MyRewardDto(r.Id, r.Year, r.SentAt, r.OpenedAt)).ToListAsync(ct);

    /// <summary>Показує працівнику його повідомлення й запам'ятовує перший перегляд.</summary>
    public async Task<MyRewardDetailsDto> Open(Guid id, CancellationToken ct)
    {
        if (user.EmployeeId is not { } me) throw NotFound();
        var r = await db.RewardStatements.FirstOrDefaultAsync(x => x.Id == id && x.PersonId == me, ct) ?? throw NotFound();
        if (r.OpenedAt is null)
        {
            r.Open(time.GetUtcNow());
            // Два вікна відкрили одночасно: перегляд уже записано, показуємо далі.
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { db.ChangeTracker.Clear(); r = await db.RewardStatements.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.PersonId == me, ct) ?? throw NotFound(); }
        }
        var e = await employees.GetEmployment(r.EmploymentId, ct);
        return new MyRewardDetailsDto(r.Id, r.Year, e?.PositionName ?? "—", e?.DepartmentName ?? "—", r.SentAt, RewardFiguresDto.From(r.Figures));
    }

    private async Task<List<SalaryMonth>> InScope(IReadOnlyCollection<Guid> ids, int year, CancellationToken ct)
    {
        var scope = await dataScope.DepartmentIds(CompensationPermissionCodes.SalaryRead, ct);
        var rows = await LastMonths(year).Where(s => ids.Contains(s.EmploymentId)).ToListAsync(ct);
        return rows.Count == ids.Count && rows.All(r => scope.Allows(r.DepartmentId)) ? rows : throw NotFound();
    }

    private async Task<Dictionary<Guid, RewardFigures>> Figures(IReadOnlyCollection<SalaryMonth> last, int year, CancellationToken ct)
    {
        var ids = last.Select(r => r.EmploymentId).ToList();
        DateOnly from = new(year, 1, 1), to = new(year, 12, 1);
        var months = (await db.SalaryMonths.AsNoTracking().Where(s => ids.Contains(s.EmploymentId) && s.Month >= from && s.Month <= to).ToListAsync(ct)).ToLookup(s => s.EmploymentId);
        var source = learning.FirstOrDefault();
        var known = source is null ? null : await source.ForYear(last.Select(r => r.PersonId).Distinct().ToList(), year, ct);
        var byPerson = known?.ToDictionary(l => l.PersonId);
        var people = last.Select(r => r.PersonId).Distinct().ToList();
        var lines = (await db.RewardLines.AsNoTracking().Where(l => l.Year == year && people.Contains(l.PersonId)).ToListAsync(ct)).ToLookup(l => (l.PersonId, l.EnterpriseId));
        return last.ToDictionary(r => r.EmploymentId, r => (byPerson is null
            ? RewardRules.Year(months[r.EmploymentId], null, null)
            : RewardRules.Year(months[r.EmploymentId], byPerson.GetValueOrDefault(r.PersonId)?.Courses ?? 0, byPerson.GetValueOrDefault(r.PersonId)?.Minutes ?? 0))
            with
            {
                // Файл — по людині й підприємству: двоє трудових відносин на одному підприємстві показують ті самі суми, про це пише текст повідомлення.
                Parts = lines[(r.PersonId, r.EnterpriseId)].OrderBy(l => RewardArticles.All.ToList().IndexOf(l.Article)).ThenBy(l => l.Name, StringComparer.Ordinal)
                    .Select(l => new RewardPart(l.Article, l.Name, l.Amount)).ToList()
            });
    }

    private async Task<IReadOnlyList<RewardRowDto>> Rows(IReadOnlyCollection<SalaryMonth> page, int year, CancellationToken ct)
    {
        var ids = page.Select(r => r.EmploymentId).ToList();
        var names = (await employees.GetCards(page.Select(r => r.PersonId).Distinct().ToList(), ct)).ToDictionary(c => c.PersonId, c => c.FullName);
        var places = (await employees.GetEmploymentsByIds(ids, ct)).ToDictionary(e => e.EmploymentId);
        var sent = await db.RewardStatements.AsNoTracking().Where(r => ids.Contains(r.EmploymentId) && r.Year == year).ToDictionaryAsync(r => r.EmploymentId, ct);
        return page.Select(r => new RewardRowDto(r.EmploymentId, names.GetValueOrDefault(r.PersonId) ?? "—", places.GetValueOrDefault(r.EmploymentId)?.DepartmentName ?? "—",
            places.GetValueOrDefault(r.EmploymentId)?.PositionName ?? "—", sent.GetValueOrDefault(r.EmploymentId)?.SentAt, sent.GetValueOrDefault(r.EmploymentId)?.OpenedAt)).ToList();
    }
}
