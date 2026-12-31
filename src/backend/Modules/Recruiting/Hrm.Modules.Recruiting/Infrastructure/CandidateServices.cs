using Hrm.Modules.Files.Contracts;
using Hrm.Modules.Recruiting.Application;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Recruiting.Infrastructure;

/// <summary>
/// Файли кандидата бачить той, хто бачить кандидата (дозвіл і область підрозділів вакансій його заявок), доки увімкнено
/// тогл recruiting.candidates. Власника беремо з прив'язки candidate_file за id файлу: після злиття вона вказує на
/// основного кандидата, навіть якщо owner у Files ще не оновлено.
/// </summary>
internal sealed class CandidateFileAccessPolicy(
    Visibility visibility, RecruitingDbContext db, ICurrentUser user, IFeatureToggles toggles) : IFileAccessPolicy
{
    public string OwnerModule => RecruitingFileOwner.Module;
    public string OwnerType => RecruitingFileOwner.Candidate;

    public async Task<bool> CanRead(Guid ownerId, Guid fileId, CancellationToken ct = default)
    {
        if (!user.Has(RecruitingPermissions.CandidateRead)
            || !await toggles.IsEnabled(RecruitingModule.CandidatesFeature.Key, ct)) return false;
        var candidateId = await db.CandidateFiles.AsNoTracking().Where(f => f.FileId == fileId)
            .Select(f => (Guid?)f.CandidateId).FirstOrDefaultAsync(ct) ?? ownerId;
        return await (await visibility.Candidates(RecruitingPermissions.CandidateRead, ct)).AnyAsync(c => c.Id == candidateId, ct);
    }
}

/// <summary>ПІБ і email для листів: події outbox їх не несуть (SDR-0001).</summary>
internal sealed class CandidateContactDirectory(RecruitingDbContext db) : ICandidateContactDirectory
{
    public async Task<CandidateContact?> Get(Guid candidateId, CancellationToken ct = default) =>
        await db.Candidates.AsNoTracking().Where(c => c.Id == candidateId)
            .Select(c => new CandidateContact(c.FullName, c.Email)).FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyDictionary<Guid, string>> Names(IReadOnlyCollection<Guid> candidateIds, CancellationToken ct = default)
    {
        var ids = candidateIds.Distinct().ToList();
        return ids.Count == 0 ? new Dictionary<Guid, string>()
            : await db.Candidates.AsNoTracking().Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.FullName, ct);
    }
}

/// <summary>Прив'язка форм інших модулів до заявки: без ПІБ і контактів, без перевірки прав (їх перевіряє викликач).</summary>
internal sealed class ApplicationDirectory(RecruitingDbContext db) : IApplicationDirectory
{
    public async Task<ApplicationRef?> Get(Guid applicationId, CancellationToken ct = default)
    {
        var row = await (from a in db.Applications.AsNoTracking()
                         join v in db.Vacancies.AsNoTracking() on a.VacancyId equals v.Id
                         join r in db.Requisitions.AsNoTracking() on v.RequisitionId equals r.Id
                         where a.Id == applicationId
                         select new { a.Id, a.CandidateId, a.VacancyId, a.DepartmentId, v.Title, v.DepartmentName, a.StageCode, a.Status, a.CreatedBy, r.StaffingUnitId })
            .FirstOrDefaultAsync(ct);
        return row is null ? null
            : new ApplicationRef(row.Id, row.CandidateId, row.VacancyId, row.DepartmentId, row.Title, row.DepartmentName,
                row.StageCode, row.Status.ToString().ToLowerInvariant(), row.CreatedBy, row.StaffingUnitId);
    }
}

/// <summary>
/// Черга психологів (етап <c>psych_check</c>) без перевірки прав: її перевіряє Psychology. Лише ПІБ кандидата, вакансія, підрозділ,
/// рекрутер і SLA етапу — без контактів і резюме.
/// </summary>
internal sealed class PsychCheckDirectory(RecruitingDbContext db) : IPsychCheckDirectory
{
    public async Task<IReadOnlyList<PsychCheckCandidate>> ListAtStage(string stageCode, int take, CancellationToken ct = default)
    {
        var page = db.Applications.AsNoTracking().Where(a => a.StageCode == stageCode && a.Status == Domain.ApplicationStatus.Active)
            .OrderBy(a => a.StageEnteredAt).ThenBy(a => a.Id).Take(Math.Max(0, take));
        var rows = await Project(page).ToListAsync(ct);
        // Порядок після join не гарантований: від найстаріших за входом на етап.
        return rows.OrderBy(r => r.StageEnteredAt).ThenBy(r => r.ApplicationId).ToList();
    }

    public async Task<PsychCheckCandidate?> Get(Guid applicationId, CancellationToken ct = default) =>
        await Project(db.Applications.AsNoTracking().Where(a => a.Id == applicationId)).FirstOrDefaultAsync(ct);

    private IQueryable<PsychCheckCandidate> Project(IQueryable<Domain.JobApplication> applications) =>
        from a in applications
        join c in db.Candidates.AsNoTracking() on a.CandidateId equals c.Id
        join v in db.Vacancies.AsNoTracking() on a.VacancyId equals v.Id
        select new PsychCheckCandidate(a.Id, a.CandidateId, c.FullName, a.VacancyId, v.Title, a.DepartmentId, v.DepartmentName, a.RecruiterId,
            a.StageEnteredAt, a.SlaDueAt,
            a.Status == Domain.ApplicationStatus.Active ? ApplicationStatuses.Active
            : a.Status == Domain.ApplicationStatus.Hired ? ApplicationStatuses.Hired
            : a.Status == Domain.ApplicationStatus.Rejected ? ApplicationStatuses.Rejected : ApplicationStatuses.Withdrawn,
            a.StageCode == RecruitingStages.PsychCheck
            || db.Transitions.Any(t => t.ApplicationId == a.Id && t.ToStage == RecruitingStages.PsychCheck));
}
