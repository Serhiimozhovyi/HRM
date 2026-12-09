using System.Text.Json.Nodes;
using Hrm.Platform.Persistence;
using Shouldly;

namespace Hrm.UnitTests;

public class AuditDiffTests
{
    [Fact]
    public void Only_changed_fields_are_written_with_old_and_new_values()
    {
        var json = JsonNode.Parse(AuditDiff.Build([
            new FieldChange("Name", "Стара", "Нова", false),
            new FieldChange("Rate", 1m, 1m, false)]))!.AsObject();

        json.Count.ShouldBe(1);
        json["Name"]!["old"]!.GetValue<string>().ShouldBe("Стара");
        json["Name"]!["new"]!.GetValue<string>().ShouldBe("Нова");
    }

    [Fact]
    public void Sensitive_values_never_reach_the_log()
    {
        var text = AuditDiff.Build([new FieldChange("TaxId", "1234567890", "0987654321", true)]);

        text.ShouldNotContain("1234567890");
        text.ShouldNotContain("0987654321");
        JsonNode.Parse(text)!["TaxId"]!["masked"]!.GetValue<bool>().ShouldBeTrue();
    }

    [Fact]
    public void Null_values_are_kept_as_null()
    {
        var json = JsonNode.Parse(AuditDiff.Build([new FieldChange("Email", null, "a@b.ua", false)]))!;
        json["Email"]!["old"].ShouldBeNull();
        json["Email"]!["new"]!.GetValue<string>().ShouldBe("a@b.ua");
    }
}
