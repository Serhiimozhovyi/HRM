using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Development.Domain;
using Hrm.Platform.Domain;
using Shouldly;

namespace Hrm.UnitTests;

/// <summary>Оцінка 360 (ADR-0029): поріг анонімності, об'єднання груп, коментарі, стани моделі, сесії, анкети й результату. Дані вигадані.</summary>
public class AssessmentTests
{
    private static readonly Guid C1 = Guid.NewGuid();
    private static readonly Guid C2 = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Ends = new(2027, 1, 15);

    private static AssessmentAnswer A(string role, int? c1, int? c2 = 3, string? strengths = null) =>
        new(role, new Dictionary<Guid, int?> { [C1] = c1, [C2] = c2 }, strengths, null);

    private static AssessmentAnswer[] Many(string role, int count, int c1 = 4) => Enumerable.Range(0, count).Select(_ => A(role, c1)).ToArray();

    private static AssessmentResult Compute(params AssessmentAnswer[] answers) => AssessmentScoring.Compute(answers, [C1, C2], 3);

    [Fact]
    public void Named_roles_are_shown_alone_and_self_never_counts_in_the_overall()
    {
        var r = Compute(A("self", 5, 5), A("manager", 3, 2));
        r.Groups.Select(g => g.Group).ShouldBe(["self", "manager"]);
        r.Overall[C1].ShouldBe(3m);
        r.Average.ShouldBe(2.5m);
        r.Withheld.ShouldBeFalse();
        Compute(A("self", 5)).Average.ShouldBeNull();
    }

    [Theory]
    [InlineData(3, 0, "peer")]
    [InlineData(3, 3, "peer,report")]
    [InlineData(3, 1, "colleagues")]
    [InlineData(1, 2, "colleagues")]
    [InlineData(2, 0, "")]
    [InlineData(0, 2, "")]
    [InlineData(1, 1, "")]
    public void Anonymous_groups_below_the_threshold_are_merged_or_withheld(int peers, int reports, string expected)
    {
        var r = Compute([.. Many("peer", peers), .. Many("report", reports)]);
        string.Join(',', r.Groups.Select(g => g.Group)).ShouldBe(expected);
        r.Withheld.ShouldBe(expected.Length == 0);
        if (expected.Length == 0) r.Average.ShouldBeNull();
    }

    [Fact]
    public void A_competency_scored_by_fewer_than_the_threshold_is_hidden_in_the_group_and_overall()
    {
        var r = Compute(A("peer", 4, null), A("peer", 5), A("peer", 3));
        r.Groups.Single().Scores[C1].ShouldBe(4m);
        r.Groups.Single().Scores[C2].ShouldBeNull();
        r.Overall[C2].ShouldBeNull();
        r.Average.ShouldBe(4m);
    }

    [Fact]
    public void Anonymous_comments_need_the_threshold_and_exclude_named_roles()
    {
        AssessmentAnswer[] two = [A("peer", 4, 3, "а"), A("report", 4, 3, "б"), A("peer", 4), A("manager", 4, 3, "керівник")];
        AssessmentScoring.AnonymousComments(two, a => a.Strengths, 3).ShouldBeEmpty();
        AssessmentScoring.AnonymousComments([.. two, A("peer", 4, 3, "в")], a => a.Strengths, 3).ShouldBe(["а", "б", "в"], ignoreOrder: true);
    }

    [Fact]
    public void Only_a_draft_model_changes()
    {
        var m = new CompetencyModel(" Модель ", null, ["Ні", "Так"]);
        m.Update("Модель 2", "Опис", ["Ні", "Іноді", "Так"]);
        m.Activate();
        Should.Throw<AppException>(() => m.Update("Х", null, ["1", "2"])).Code.ShouldBe("model_locked");
        Should.Throw<AppException>(m.Activate).Code.ShouldBe("model_status_invalid");
        m.Archive();
        Should.Throw<AppException>(m.Archive).Code.ShouldBe("model_status_invalid");
        m.IsSample.ShouldBeFalse();
    }

    [Fact]
    public void Session_states_and_locked_fields()
    {
        var model = Guid.NewGuid();
        var s = new AssessmentSession("Сесія", model, ["peer", "self"], Ends, User);
        s.Roles.ShouldBe(["self", "peer"]);
        Should.Throw<AppException>(() => s.Close(Now)).Code.ShouldBe("assessment_status_invalid");
        s.Activate(Now, 3);
        s.Update("Нова назва", model, ["self", "peer"], Ends.AddDays(1));
        Should.Throw<AppException>(() => s.Update("Х", Guid.NewGuid(), ["self", "peer"], Ends)).Code.ShouldBe("assessment_locked");
        Should.Throw<AppException>(() => s.Update("Х", model, ["self"], Ends)).Code.ShouldBe("assessment_locked");
        s.Close(Now);
        Should.Throw<AppException>(() => s.Cancel(Now)).Code.ShouldBe("assessment_status_invalid");
        Should.Throw<AppException>(() => s.Update("Х", model, ["self", "peer"], Ends)).Code.ShouldBe("assessment_status_invalid");
    }

    [Fact]
    public void A_rater_answers_once_and_self_cannot_decline()
    {
        var r = new AssessmentRater(Guid.NewGuid(), Guid.NewGuid(), "peer");
        r.Submit();
        Should.Throw<AppException>(r.Submit).Code.ShouldBe("assessment_answered");
        Should.Throw<AppException>(r.Decline).Code.ShouldBe("assessment_answered");
        r.Reopen();
        r.Decline();
        r.Status.ShouldBe("declined");
        Should.Throw<AppException>(new AssessmentRater(Guid.NewGuid(), Guid.NewGuid(), "self").Decline).Code.ShouldBe("assessment_self_decline");
    }

    [Fact]
    public void Release_needs_a_conclusion_and_locks_it()
    {
        var x = new AssessmentSubject(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        Should.Throw<AppException>(() => x.Release(Now, User)).Code.ShouldBe("conclusion_required");
        x.SetConclusion("шифр", User);
        x.Release(Now, User);
        x.IntegrationEvents.OfType<AssessmentReleased>().Single().SubjectId.ShouldBe(x.Id);
        Should.Throw<AppException>(() => x.SetConclusion("інший", User)).Code.ShouldBe("assessment_released");
        Should.Throw<AppException>(() => x.Release(Now, User)).Code.ShouldBe("assessment_released");
    }

    [Fact]
    public void The_sample_model_fits_the_limits_and_says_it_is_a_test()
    {
        SampleCompetencyModel.Title.ShouldContain("Тестова");
        SampleCompetencyModel.Scale.Count.ShouldBeInRange(AssessmentLimits.MinScale, AssessmentLimits.MaxScale);
        SampleCompetencyModel.Items.Count.ShouldBeLessThanOrEqualTo(AssessmentLimits.MaxCompetencies);
    }
}
