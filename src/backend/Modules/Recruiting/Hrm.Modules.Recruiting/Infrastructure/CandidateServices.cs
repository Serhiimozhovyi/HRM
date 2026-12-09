using Hrm.Modules.Files.Contracts;
using Hrm.Modules.Recruiting.Application;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Recruiting.Infrastructure;

/// <summary>Файли кандидата бачить той, хто бачить кандидата (дозвіл і область підрозділів вакансій його заявок).</summary>
internal sealed class CandidateFileAccessPolicy(Visibility visibility, ICurrentUser user) : IFileAccessPolicy
{
    public string OwnerModule => RecruitingFileOwner.Module;
    public string OwnerType => RecruitingFileOwner.Candidate;

    public async Task<bool> CanRead(Guid ownerId, CancellationToken ct = default) =>
        user.Has(RecruitingPermissions.CandidateRead)
        && await (await visibility.Candidates(RecruitingPermissions.CandidateRead, ct)).AnyAsync(c => c.Id == ownerId, ct);
}

/// <summary>ПІБ і email для листів: події outbox їх не несуть (SDR-0001).</summary>
internal sealed class CandidateContactDirectory(RecruitingDbContext db) : ICandidateContactDirectory
{
    public async Task<CandidateContact?> Get(Guid candidateId, CancellationToken ct = default) =>
        await db.Candidates.AsNoTracking().Where(c => c.Id == candidateId)
            .Select(c => new CandidateContact(c.FullName, c.Email)).FirstOrDefaultAsync(ct);
}
