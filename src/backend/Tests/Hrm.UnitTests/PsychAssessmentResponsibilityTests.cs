using Hrm.Modules.Psychology.Domain;
using Hrm.Platform.Domain;
using Shouldly;

namespace Hrm.UnitTests;

/// <summary>Відповідальність керівника за «умовно рекомендовано» прив'язана до редакції висновку (TDD «Психологія, зріз 2», юніт; ADR-0024).</summary>
public class PsychAssessmentResponsibilityTests
{
    private static readonly DateTimeOffset Now = new(2027, 3, 1, 9, 0, 0, TimeSpan.Zero);

    private static Assessment Final(string conclusion)
    {
        var card = new Assessment("hash", null, null, ActivityTypes.Diagnostics, Guid.NewGuid(), new DateOnly(2027, 2, 28), 1, Now, CandidateConsentSources.Written);
        card.UpdateMeta(card.Procedures[0], ActivityTypes.Diagnostics, card.HeldOn, conclusion);
        card.Procedures[0].SetComment("коментар", null);
        card.Finalize(card.Procedures[0], Now);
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

        card.Amend(card.Procedures[0], AssessmentConclusions.Conditional, "нові рекомендації", Now.AddDays(1));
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
        draft.UpdateMeta(draft.Procedures[0], ActivityTypes.Interview, draft.HeldOn, AssessmentConclusions.Conditional);
        Should.Throw<InvalidOperationException>(() => draft.AcceptResponsibility(Guid.NewGuid(), 0, Now));
    }

    [Fact]
    public void Amending_conditional_to_recommended_no_longer_needs_responsibility()
    {
        var card = Final(AssessmentConclusions.Conditional);
        card.Amend(card.Procedures[0], AssessmentConclusions.Recommended, null, Now.AddDays(1));
        card.Conclusion.ShouldBe(AssessmentConclusions.Recommended);
        card.ResponsibilityCurrent.ShouldBeFalse();
    }

    [Theory]
    [InlineData(AssessmentConclusions.Recommended, AssessmentConclusions.Conditional, AssessmentConclusions.Conditional)]
    [InlineData(AssessmentConclusions.Conditional, AssessmentConclusions.Recommended, AssessmentConclusions.Conditional)]
    [InlineData(AssessmentConclusions.Conditional, AssessmentConclusions.NotRecommended, AssessmentConclusions.NotRecommended)]
    public void Card_conclusion_is_the_strictest_of_transferred_procedures_and_a_new_transfer_resets_responsibility(string first, string second, string card)
    {
        var a = Final(first);
        if (first == AssessmentConclusions.Conditional) a.AcceptResponsibility(Guid.NewGuid(), 1, Now);
        var p = a.AddProcedure(ActivityTypes.Interview, Guid.NewGuid(), a.HeldOn.AddDays(1), 1, Now, CandidateConsentSources.Oral);
        a.UpdateMeta(p, ActivityTypes.Interview, p.HeldOn, second);
        p.SetComment("коментар", null);
        // Чернетка другої процедури не змінює ні висновку, ні редакції, ні прийняття.
        a.Conclusion.ShouldBe(first);
        a.Revision.ShouldBe(1);
        a.ResponsibilityCurrent.ShouldBe(first == AssessmentConclusions.Conditional);

        a.Finalize(p, Now.AddDays(1));
        a.Conclusion.ShouldBe(card);
        a.Revision.ShouldBe(2);
        a.ResponsibilityCurrent.ShouldBeFalse();
        a.Deciding().Conclusion.ShouldBe(card);
        a.HeldOn.ShouldBe(p.HeldOn);
    }

    [Fact]
    public void Discarding_a_draft_procedure_keeps_the_transferred_conclusion()
    {
        var a = Final(AssessmentConclusions.Conditional);
        a.AcceptResponsibility(Guid.NewGuid(), 1, Now);
        var p = a.AddProcedure(ActivityTypes.Interview, Guid.NewGuid(), a.HeldOn.AddDays(1), 1, Now, CandidateConsentSources.Oral);
        a.RemoveProcedure(p);
        a.ActivityType.ShouldBe(ActivityTypes.Diagnostics);
        a.ResponsibilityCurrent.ShouldBeTrue();
        Should.Throw<AppException>(() => a.RemoveProcedure(a.Procedures[0])).Code.ShouldBe("assessment_final");
    }
}
