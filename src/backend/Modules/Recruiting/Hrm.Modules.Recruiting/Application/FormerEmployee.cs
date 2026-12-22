using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Modules.Recruiting.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Recruiting.Application;

// ---- Колишній працівник серед кандидатів (Q-72), тогл recruiting.former-employee ----

/// <summary>
/// Чи працював кандидат у компанії раніше. Ні дат, ні посади, ні причини звільнення, ні рекомендації про повторний найм: з ними — до HRBP.
/// <see cref="ExitCaseId"/> — лише тому, хто й так може відкрити цю справу звільнення.
/// </summary>
public sealed record FormerEmployeeDto(bool IsFormer, Guid? ExitCaseId);

public sealed record GetFormerEmployeeQuery(Guid CandidateId) : IQuery<FormerEmployeeDto>;

internal sealed class GetFormerEmployeeHandler(
    RecruitingDbContext db, Visibility visibility, IEmployeeDirectory people, IEmploymentFacts employments, IExitCaseLinks exits, IAccessLog log,
    IDataScope scope, ICurrentUser user, TimeProvider time) : IQueryHandler<GetFormerEmployeeQuery, FormerEmployeeDto>
{
    /// <summary>Сутність журналу доступу: id кандидата, про якого показано позначку.</summary>
    public const string AccessEntity = "candidate_former_employee";

    public async Task<FormerEmployeeDto> Handle(GetFormerEmployeeQuery query, CancellationToken ct)
    {
        var candidate = await visibility.Candidate(query.CandidateId, RecruitingPermissions.CandidateRead, ct);
        // Рекрутер і HRBP (право на справи звільнення з причинами); керівник найму позначки не бачить.
        if (!await MaySee(candidate.Id, ct)) throw new ForbiddenException();

        // Лише точний збіг нормалізованого email: ПІБ — не доказ, а телефону в копії 1С (Org) немає.
        var emails = await db.CandidateIdentities.AsNoTracking().Where(i => i.CandidateId == candidate.Id && i.Kind == IdentityKind.Email)
            .Select(i => i.Value).ToListAsync(ct);
        var none = new FormerEmployeeDto(false, null);
        if (emails.Count == 0) return none;
        var persons = (await people.FindPersonsByEmail(emails, ct)).Select(p => p.PersonId).Distinct().ToList();
        if (persons.Count == 0) return none;
        var today = KyivCalendar.DateOf(time.GetUtcNow());
        var placements = await employments.GetPlacements(persons, today, ct);
        if (!FormerEmployeeRules.IsFormer(placements, today)) return none;

        var exitCase = await exits.FindReadable(persons, ct);
        await log.Record(AccessEntity, candidate.Id, AccessActions.View, ct);
        return new FormerEmployeeDto(true, exitCase);
    }

    private async Task<bool> MaySee(Guid candidateId, CancellationToken ct)
    {
        if (user.Has(RecruitingPermissions.CandidateWrite)
            && await (await visibility.Candidates(RecruitingPermissions.CandidateWrite, ct)).AnyAsync(c => c.Id == candidateId, ct)) return true;
        if (!user.Has(exits.ReaderPermission)) return false;
        var allowed = await scope.DepartmentIds(exits.ReaderPermission, ct);
        var ids = allowed.DepartmentIds.ToList();
        return allowed.Unrestricted || await db.Applications.AnyAsync(a => a.CandidateId == candidateId && ids.Contains(a.DepartmentId), ct);
    }
}

public static class FormerEmployeeRules
{
    /// <summary>
    /// Колишній: зараз не працює ніде (жодна з осіб із цим email) і хоч одні трудові відносини вже закінчились. Прийнятий, але ще не вийшов, — не
    /// колишній. Одна людина на двох підприємствах має в 1С кілька записів з одним email, тож дивимось на всіх разом.
    /// </summary>
    public static bool IsFormer(IReadOnlyCollection<PersonPlacement> placements, DateOnly today) =>
        placements.All(p => !p.Active) && placements.Any(p => p.LastEnd is { } end && end < today);
}
