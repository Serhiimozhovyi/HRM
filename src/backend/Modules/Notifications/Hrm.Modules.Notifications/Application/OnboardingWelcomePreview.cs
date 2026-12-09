using Hrm.Modules.Notifications.Contracts;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Hrm.Modules.Notifications.Domain;
using Hrm.Modules.Notifications.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Notifications.Application;

public sealed record WelcomePreviewDto(int Version, bool Complete, string? To, string Subject, string Body);

public sealed record GetWelcomePreviewQuery(Guid CaseId) : IQuery<WelcomePreviewDto>;

/// <summary>
/// Перегляд welcome-листа до відправки — той самий рендер, що й у листі. Живе в Notifications (Onboarding на неї не
/// посилається); область перевіряє джерело даних: чужа справа — 404.
/// </summary>
internal sealed class GetWelcomePreviewHandler(NotificationsDbContext db, IWelcomeLetterSource source, ISettings settings)
    : IQueryHandler<GetWelcomePreviewQuery, WelcomePreviewDto>
{
    public async Task<WelcomePreviewDto> Handle(GetWelcomePreviewQuery query, CancellationToken ct)
    {
        var letter = await source.GetVisible(query.CaseId, ct) ?? throw new NotFoundException("case_not_found", "Справу новачка не знайдено.");
        var code = await settings.Get("onboarding.welcome-template", OnboardingTemplateCodes.Welcome, ct);
        var template = await db.Templates.AsNoTracking().FirstOrDefaultAsync(t => t.Code == code && t.Channel == Channels.Email, ct)
            ?? throw new AppException("template_not_found", "Шаблон welcome-листа не знайдено.", 404);
        var model = WelcomeModel.From(letter);
        return new WelcomePreviewDto(letter.Version + 1, letter.IsComplete, letter.PersonalEmail,
            Scribe.Render(template.Subject, model), Scribe.Render(template.Body, model));
    }
}
