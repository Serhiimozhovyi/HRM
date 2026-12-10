using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Onboarding.Domain;
using Hrm.Modules.Onboarding.Infrastructure;
using Hrm.Platform.Features;

namespace Hrm.Modules.Onboarding.Application;

/// <summary>
/// Єдине визначення «настав час рішення по ВТ» для огляду новачків (<c>DecisionDue</c>) і вхідних дій (<c>onboarding.probation-decision</c>):
/// справа у <c>probation</c>/<c>extended</c>, є кінець ВТ, до нього лишилося не більше найбільшого порога нагадування
/// (<c>onboarding.decision-remind-days</c>; прострочений кінець теж «настав час»), а чинного (не скинутого) остаточного рішення
/// немає. Продовження остаточним не вважається: новий кінець ВТ потребує нового рішення.
/// </summary>
internal static class ProbationDecisionRule
{
    /// <summary>Остання дата кінця ВТ, для якої рішення вже «настало»: сьогодні + найбільший поріг нагадування.</summary>
    public static async Task<DateOnly> Horizon(ISettings settings, DateOnly today, CancellationToken ct)
    {
        var maxRemind = OnboardingSettings.ParseDays(
            await settings.Get(OnboardingSettings.DecisionRemindDays, OnboardingSettings.DefaultDecisionRemindDays, ct),
            OnboardingSettings.DefaultDecisionRemindDays).Max();
        return today.AddDays(maxRemind);
    }

    /// <summary>Справи, за якими настав час рішення (<paramref name="horizon"/> — результат <see cref="Horizon"/>).</summary>
    public static IQueryable<OnboardingCase> DecisionDue(this IQueryable<OnboardingCase> cases, OnboardingDbContext db, DateOnly horizon) =>
        cases.Where(c => (c.Status == CaseStatuses.Probation || c.Status == CaseStatuses.Extended)
                         && c.ProbationEndDate != null && c.ProbationEndDate <= horizon
                         && !db.Decisions.Any(d => d.CaseId == c.Id && d.RevokedAt == null && d.Decision != ProbationDecisions.Extended));
}
