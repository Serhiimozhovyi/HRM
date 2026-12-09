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
