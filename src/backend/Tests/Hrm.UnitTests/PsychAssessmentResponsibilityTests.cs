using Hrm.Modules.Psychology.Domain;
using Shouldly;

namespace Hrm.UnitTests;

/// <summary>Відповідальність керівника за «умовно рекомендовано» прив'язана до редакції висновку (TDD «Психологія, зріз 2», юніт; ADR-0024).</summary>
public class PsychAssessmentResponsibilityTests
{
    private static readonly DateTimeOffset Now = new(2027, 3, 1, 9, 0, 0, TimeSpan.Zero);

    private static Assessment Final(string conclusion)
    {
        var card = new Assessment("hash", null, null, ActivityTypes.Diagnostics, Guid.NewGuid(), new DateOnly(2027, 2, 28), 1, Now, CandidateConsentSources.Written);
        card.UpdateMeta(ActivityTypes.Diagnostics, card.HeldOn, conclusion);
        card.SetComment("коментар", null);
        card.Finalize(Now);
        return card;
    }

    [Fact]
    public void Responsibility_accepted_for_revision_one_is_lost_after_amend_and_can_be_accepted_again()
    {
        var card = Final(AssessmentConclusions.Conditional);
        card.ResponsibilityCurrent.ShouldBeFalse();
        var manager = Guid.NewGuid();
        card.AcceptResponsibility(manager, 1, Now);
        card.ResponsibilityCurrent.ShouldBeTrue();
        card.ResponsibilityBy.ShouldBe(manager);

        card.Amend(AssessmentConclusions.Conditional, "нові рекомендації", Now.AddDays(1));
        card.Revision.ShouldBe(2);
        card.ResponsibilityCurrent.ShouldBeFalse();
        card.ResponsibilityRevision.ShouldBe(1);
        card.AcceptResponsibility(manager, 2, Now.AddDays(2));
        card.ResponsibilityCurrent.ShouldBeTrue();
    }

    [Fact]
    public void Responsibility_is_accepted_only_for_the_current_revision_of_a_final_conditional()
    {
        Should.Throw<InvalidOperationException>(() => Final(AssessmentConclusions.Recommended).AcceptResponsibility(Guid.NewGuid(), 1, Now));
        Should.Throw<InvalidOperationException>(() => Final(AssessmentConclusions.Conditional).AcceptResponsibility(Guid.NewGuid(), 2, Now));
        var draft = new Assessment("hash", null, null, ActivityTypes.Interview, Guid.NewGuid(), new DateOnly(2027, 2, 28), 1, Now, CandidateConsentSources.Oral);
        draft.UpdateMeta(ActivityTypes.Interview, draft.HeldOn, AssessmentConclusions.Conditional);
        Should.Throw<InvalidOperationException>(() => draft.AcceptResponsibility(Guid.NewGuid(), 0, Now));
    }

    [Fact]
    public void Amending_conditional_to_recommended_no_longer_needs_responsibility()
    {
        var card = Final(AssessmentConclusions.Conditional);
        card.Amend(AssessmentConclusions.Recommended, null, Now.AddDays(1));
        card.Conclusion.ShouldBe(AssessmentConclusions.Recommended);
        card.ResponsibilityCurrent.ShouldBeFalse();
    }
}
