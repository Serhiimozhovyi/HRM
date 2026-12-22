using FluentValidation;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Onboarding.Domain;
using Hrm.Modules.Onboarding.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Hrm.Platform.Work;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Onboarding.Application;

/// <summary>
/// Виключення новачка з автоматизації (БВ-7): лише кадровик справи (<c>onboarding.case.manage</c>). Зупиняються нагадування самому новачку й
/// автопризначення навчання; пункти, точки й призначення лишаються видимими, нагадування керівнику, ІТ та іншим виконавцям працюють.
/// </summary>
public sealed record ExcludeFromAutomationCommand(Guid Id, string Reason) : ICommand<CaseCardDto>;

internal sealed class ExcludeFromAutomationValidator : AbstractValidator<ExcludeFromAutomationCommand>
{
    public ExcludeFromAutomationValidator() => RuleFor(x => x.Reason).NotEmpty().MaximumLength(AutomationExclusion.MaxReason)
        .WithMessage($"Вкажіть причину (до {AutomationExclusion.MaxReason} символів).");
}

internal sealed class ExcludeFromAutomationHandler(OnboardingDbContext db, CaseAccess access, ICurrentUser user, CaseViews views, TimeProvider time)
    : ICommandHandler<ExcludeFromAutomationCommand, CaseCardDto>
{
    public Task<CaseCardDto> Handle(ExcludeFromAutomationCommand command, CancellationToken ct) =>
        Concurrency.Retry(db, async () =>
        {
            var c = await access.LoadForManage(command.Id, ct);
            c.EnsureActive();
            if (await db.AutomationExclusions.AnyAsync(x => x.CaseId == c.Id && x.ResumedAt == null, ct))
                throw new AppException("already_excluded", "Людину вже виключено з автоматизації.", 409);
            var now = time.GetUtcNow();
            db.AutomationExclusions.Add(new AutomationExclusion(c.Id, command.Reason, user.UserId, now));
            // Паралельне виключення тієї самої справи конфліктує за xmin, а не за індексом.
            db.Touch(c);
            CaseLog.Add(db, c.Id, CaseEventKinds.AutomationExcluded, user.UserId, now);
            await db.SaveChangesAsync(ct);
            return await views.Card(c, ct);
        });
}

public sealed record ResumeAutomationCommand(Guid Id) : ICommand<CaseCardDto>;

internal sealed class ResumeAutomationHandler(OnboardingDbContext db, CaseAccess access, ICurrentUser user, CaseViews views, TimeProvider time)
    : ICommandHandler<ResumeAutomationCommand, CaseCardDto>
{
    public Task<CaseCardDto> Handle(ResumeAutomationCommand command, CancellationToken ct) =>
        Concurrency.Retry(db, async () =>
        {
            var c = await access.LoadForManage(command.Id, ct);
            c.EnsureActive();
            var current = await db.AutomationExclusions.FirstOrDefaultAsync(x => x.CaseId == c.Id && x.ResumedAt == null, ct)
                ?? throw new AppException("not_excluded", "Автоматизація для цієї людини вже працює.", 409);
            var now = time.GetUtcNow();
            current.Resume(user.UserId, now);
            db.Touch(c);
            CaseLog.Add(db, c.Id, CaseEventKinds.AutomationResumed, user.UserId, now);
            await db.SaveChangesAsync(ct);
            return await views.Card(c, ct);
        });
}

public static class CaseEventKinds
{
    public const string AutomationExcluded = "automation_excluded";
    public const string AutomationResumed = "automation_resumed";
}

/// <summary>Діє, лише поки справа активна й тогли увімкнено: закрита справа виключення не тримає.</summary>
internal sealed class AutomationExclusions(OnboardingDbContext db, IFeatureToggles toggles) : IAutomationExclusions
{
    public async Task<bool> IsExcluded(Guid personId, CancellationToken ct = default) =>
        await Enabled(toggles, ct)
        && await db.AutomationExclusions.AnyAsync(x => x.ResumedAt == null && db.Cases.Any(c => c.Id == x.CaseId && c.PersonId == personId
            && (c.Status == CaseStatuses.Preboarding || c.Status == CaseStatuses.Probation || c.Status == CaseStatuses.Extended)), ct);

    public static async Task<bool> Enabled(IFeatureToggles toggles, CancellationToken ct) =>
        await toggles.IsEnabled(OnboardingFeatureKeys.Module, ct) && await toggles.IsEnabled(OnboardingModule.AutomationExclusionFeature.Key, ct);
}

/// <summary>Наставники чинних справ адаптації для правил навчання; вимкнений модуль — нікого.</summary>
internal sealed class MentorAssignments(OnboardingDbContext db, IFeatureToggles toggles) : IMentorAssignments
{
    public async Task<IReadOnlyList<MentorAssignment>> Active(CancellationToken ct = default)
    {
        if (!await toggles.IsEnabled(OnboardingFeatureKeys.Module, ct)) return [];
        return await db.Cases.AsNoTracking().Where(c => c.MentorUserId != null && CaseStatuses.Active.Contains(c.Status))
            .OrderBy(c => c.Id).Select(c => new MentorAssignment(c.Id, c.MentorUserId!.Value)).ToListAsync(ct);
    }
}
