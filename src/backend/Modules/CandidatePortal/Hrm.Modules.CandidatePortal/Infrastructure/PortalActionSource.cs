using Hrm.Modules.CandidatePortal.Application;
using Hrm.Modules.CandidatePortal.Contracts;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Hrm.Platform.Work;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.CandidatePortal.Infrastructure;

/// <summary>
/// Вхідна дія кадровика «Перевірити анкету»: надіслані кандидатом і ще не перевірені анкети в області <c>portal.questionnaire.verify</c>. Строку в BRD
/// немає, тому дія без дати й не буває простроченою. ПІБ — той самий, що в списку анкет, який цей користувач бачить.
/// </summary>
internal sealed class PortalActionSource(QuestionnaireAccess access, ICurrentUser user, IFeatureToggles toggles, ICandidateContactDirectory contacts) : IPendingActionSource
{
    public const string ModuleName = "CandidatePortal";
    public const string QuestionnaireVerify = "portal.questionnaire-verify";

    public string Module => ModuleName;

    public async Task<PendingActionPage> ForCurrentUser(int max, CancellationToken ct)
    {
        if (user.UserId is null || max <= 0 || !user.Has(PortalPermissions.QuestionnaireVerify)
            || !await toggles.IsEnabled(CandidatePortalModule.QuestionnairesFeature.Key, ct)) return PendingActionPage.Empty;
        var query = (await access.Visible(PortalPermissions.QuestionnaireVerify, ct)).AsNoTracking()
            .Where(q => q.Status == QuestionnaireStatuses.Submitted && q.PurgedAt == null && q.ClosedAt == null);
        var total = await query.CountAsync(ct);
        if (total == 0) return PendingActionPage.Empty;
        var rows = await query.OrderBy(q => q.SubmittedAt).ThenBy(q => q.Id).Take(max)
            .Select(q => new { q.Id, q.CandidateId, q.VacancyTitle, q.DepartmentName }).ToListAsync(ct);
        var names = user.Has(PortalPermissions.QuestionnaireRead) ? await contacts.Names(rows.Select(r => r.CandidateId).Distinct().ToList(), ct) : new Dictionary<Guid, string>();
        return new PendingActionPage(rows.Select(r => new PendingAction($"{QuestionnaireVerify}:{r.Id}", ModuleName, QuestionnaireVerify,
            "Перевірити анкету", r.VacancyTitle, r.DepartmentName, null, false, $"/portal/questionnaires/{r.Id}", names.GetValueOrDefault(r.CandidateId))).ToList(), total, 0);
    }
}
