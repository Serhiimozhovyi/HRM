using Hrm.Modules.CandidatePortal.Application;
using Hrm.Modules.CandidatePortal.Contracts;
using Hrm.Modules.CandidatePortal.Domain;
using Hrm.Modules.Files.Contracts;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.CandidatePortal.Infrastructure;

/// <summary>
/// Документи анкети читають кадровик (portal.questionnaire.read) і служба безпеки (portal.questionnaire.security) у межах
/// області підрозділу вакансії, доки увімкнено тогл portal.questionnaires. Рекрутер і керівник файлів не бачать.
/// </summary>
internal sealed class QuestionnaireFileAccessPolicy(
    PortalDbContext db, IDataScope scope, ICurrentUser user, IFeatureToggles toggles) : IFileAccessPolicy
{
    public string OwnerModule => PortalFileOwner.Module;
    public string OwnerType => PortalFileOwner.Questionnaire;

    public async Task<bool> CanRead(Guid ownerId, Guid fileId, CancellationToken ct = default)
    {
        if (!await toggles.IsEnabled(CandidatePortalModule.QuestionnairesFeature.Key, ct)) return false;
        var questionnaire = await db.Questionnaires.AsNoTracking().Where(q => q.Id == ownerId)
            // Документи чернетки — лише після надсилання анкети (Q-319).
            .Where(q => q.Status != QuestionnaireStatuses.Sent && q.Status != QuestionnaireStatuses.Opened)
            .Select(q => new { q.DepartmentId, q.CreatedBy }).FirstOrDefaultAsync(ct);
        if (questionnaire is null) return false;
        foreach (var permission in new[] { PortalPermissions.QuestionnaireRead, PortalPermissions.QuestionnaireSecurity })
        {
            if (!user.Has(permission)) continue;
            var allowed = await scope.DepartmentIds(permission, ct);
            if (allowed.Allows(questionnaire.DepartmentId) || (allowed.Own && user.UserId is { } me && questionnaire.CreatedBy == me)) return true;
        }
        return false;
    }
}

/// <summary>Статус анкети для карти найму Recruiting (порт інвертовано): лише тому, хто має portal.questionnaire.status і область.</summary>
internal sealed class QuestionnaireStatusSource(PortalDbContext db, IDataScope scope, ICurrentUser user, IFeatureToggles toggles)
    : IQuestionnaireStatusSource
{
    public async Task<QuestionnaireStatusInfo?> Get(Guid applicationId, CancellationToken ct = default)
    {
        if (!user.Has(PortalPermissions.QuestionnaireStatus)
            || !await toggles.IsEnabled(CandidatePortalModule.QuestionnairesFeature.Key, ct)) return null;
        var q = await db.Questionnaires.AsNoTracking().FirstOrDefaultAsync(x => x.ApplicationId == applicationId, ct);
        if (q is null) return null;
        var allowed = await scope.DepartmentIds(PortalPermissions.QuestionnaireStatus, ct);
        if (!(allowed.Allows(q.DepartmentId) || (allowed.Own && user.UserId is { } me && q.CreatedBy == me))) return null;
        return new QuestionnaireStatusInfo(q.Id, q.Status, q.SentAt, q.OpenedAt, q.SubmittedAt, q.VerifiedAt);
    }
}

/// <summary><c>person_id</c> з анкети заявки для Onboarding: без ПІБ і без перевірки прав (їх перевіряє викликач).</summary>
internal sealed class FutureEmployeeLookup(PortalDbContext db) : IFutureEmployeeLookup
{
    public async Task<Guid?> Get(Guid applicationId, CancellationToken ct = default) =>
        await db.Questionnaires.AsNoTracking().Where(q => q.ApplicationId == applicationId && q.PurgedAt == null)
            .Select(q => q.FuturePersonId).FirstOrDefaultAsync(ct);
}
