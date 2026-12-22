using System.Text.Json;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Recruiting.Application;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Platform.Domain;
using Shouldly;

namespace Hrm.UnitTests;

public class RequisitionContentTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);

    private static Requisition New() =>
        Requisition.Create(new StaffingUnitInfo(Guid.NewGuid(), Guid.NewGuid(), "Відділ", "Агроном", null, 1m, null, null), 1, "{}");

    [Fact]
    public void Edit_adds_a_version_and_refuses_a_stale_one()
    {
        var r = New();
        var version = r.Edit(1, 2, """{"description":"Нове"}""", Guid.NewGuid());

        version.Number.ShouldBe(2);
        version.Headcount.ShouldBe(2);
        r.Version.ShouldBe(2);
        Should.Throw<AppException>(() => r.Edit(1, 3, "{}", null)).Code.ShouldBe("requisition_version_conflict");
    }

    [Fact]
    public void Returned_requisition_is_editable_again_and_the_next_submit_is_a_new_round()
    {
        var r = New();
        r.Submit(null, Now);
        Should.Throw<AppException>(() => r.Edit(1, 1, "{}", null)).Code.ShouldBe("requisition_invalid_status");

        r.Return(Guid.NewGuid(), Now, "Уточніть обов'язки");
        r.Status.ShouldBe(RequisitionStatus.Draft);
        r.ReturnedAt.ShouldBe(Now);
        r.DecisionComment.ShouldBe("Уточніть обов'язки");

        r.Edit(1, 1, """{"description":"Уточнено"}""", null);
        r.Submit(null, Now);
        r.ReturnedAt.ShouldBeNull();
        r.DecisionComment.ShouldBeNull();
        r.IntegrationEvents.OfType<RequisitionSubmitted>().Select(e => e.Round).ShouldBe([1, 2]);
        r.IntegrationEvents.OfType<RequisitionDecided>().Single().Outcome.ShouldBe(RequisitionOutcomes.Returned);
    }

    [Fact]
    public void Whoever_edited_the_content_cannot_approve_it()
    {
        var editor = Guid.NewGuid();
        var r = New();
        r.Edit(1, 1, """{"description":"x"}""", editor);
        r.Submit(null, Now);

        Should.Throw<AppException>(() => r.Approve(editor, Now, null)).Code.ShouldBe("self_approval");
        Should.Throw<AppException>(() => r.Return(editor, Now, "ні")).Code.ShouldBe("self_approval");
        r.Approve(Guid.NewGuid(), Now, null);
    }

    [Fact]
    public void Custom_fields_are_checked_and_required_ones_are_reported()
    {
        static IReadOnlyList<(string Field, string Message)> Check(string json) =>
            RequisitionFields.Validate(JsonDocument.Parse(json).RootElement);

        Check("""{"custom":[{"label":"Графік","value":"5/2","required":true}]}""").ShouldBeEmpty();
        Check("""{"custom":[{"label":"","value":"5/2"}]}""").Single().Field.ShouldBe("fields.custom");
        Check("""{"custom":[{"label":"Графік","value":5}]}""").Single().Field.ShouldBe("fields.custom");
        Check("""{"custom":"текст"}""").Single().Field.ShouldBe("fields.custom");

        RequisitionFields.MissingRequired("""{"custom":[{"label":"Графік","value":" ","required":true},{"label":"Авто","value":""}]}""").ShouldBe(["Графік"]);
        RequisitionFields.MissingRequired("{}").ShouldBeEmpty();
    }

    [Fact]
    public void Custom_and_internal_fields_stay_out_of_the_public_part()
    {
        var part = RequisitionFields.PublicOnly("""{"reason":"таємно","competencies":["Уважність"],"custom":[{"label":"Внутрішнє","value":"таємно"}]}""");
        part.GetRawText().ShouldNotContain("таємно");
        part.GetProperty("competencies")[0].GetString().ShouldBe("Уважність");
    }
}
