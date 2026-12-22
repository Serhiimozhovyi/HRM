using System.Text.Json.Nodes;
using Hrm.Modules.CandidatePortal.Domain;
using Shouldly;

namespace Hrm.UnitTests;

/// <summary>
/// Шаблон анкети v3 (TDD questionnaire-fields-v2, PR 2): ознайомлення §17, пільги (Q-308), повідомлення про наслідки, проєкція
/// «Особового листка» (Q-307) і зворотна сумісність v1/v2.
/// </summary>
public class QuestionnaireTemplateV3Tests
{
    private static readonly DateOnly Today = new(2026, 12, 14);
    private static readonly QuestionnaireChecker V3 = new(QuestionnaireTemplate.V3, Today);
    private static readonly HashSet<string> Docs = ["tax_id", "id_card"];

    private static JsonObject FullRoot()
    {
        var root = QuestionnaireTemplateTests.ValidRoot();
        root["personal"] = QuestionnaireTemplateTests.ValidPersonal();
        return root;
    }

    private static TemplateField Field(QuestionnaireTemplate t, string section, string key) => t.Section(section)!.Fields.First(f => f.Key == key);

    [Fact]
    public void V3_consent_section_has_benefits_protected_and_required_acknowledgements()
    {
        var t = QuestionnaireTemplate.V3;
        Field(t, "consent", "has_benefits").Type.ShouldBe(FieldType.Checkbox);
        Field(t, "consent", "has_benefits").Required.ShouldBeFalse();
        var benefits = Field(t, "consent", "benefits");
        benefits.Protected.ShouldBeTrue();
        benefits.Required.ShouldBeFalse();
        benefits.MaxLength.ShouldBe(1000);
        Field(t, "consent", "ack_personal_data").Required.ShouldBeTrue();
        Field(t, "consent", "ack_internal_rules").Required.ShouldBeTrue();
        t.Section("consent")!.Description.ShouldBe(ConsentTexts.ConsequencesNotice);
        t.Section("consent")!.Fields.Last().Key.ShouldBe("signature_name");
    }

    [Fact]
    public void V1_and_v2_consent_sections_are_unchanged()
    {
        foreach (var t in new[] { QuestionnaireTemplate.V1, QuestionnaireTemplate.V2 })
        {
            t.Section("consent")!.Fields.Select(f => f.Key).ShouldBe(["personal_data_consent", "accuracy_confirmed", "signature_name"]);
            t.Section("consent")!.Description.ShouldBeNull();
        }
    }

    [Fact]
    public void V3_requires_both_acknowledgements_to_submit()
    {
        var root = FullRoot();
        V3.CheckAll(root, Docs).Select(i => i.Path).ShouldBe(["consent.ack_personal_data", "consent.ack_internal_rules"], ignoreOrder: true);

        root["consent"]!["ack_personal_data"] = true;
        root["consent"]!["ack_internal_rules"] = false;
        V3.CheckAll(root, Docs).ShouldContain(i => i.Path == "consent.ack_internal_rules");

        root["consent"]!["ack_internal_rules"] = true;
        V3.CheckAll(root, Docs).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    public void Benefits_text_without_the_flag_is_rejected_on_submit_but_not_in_draft(bool? flag)
    {
        var root = FullRoot();
        var consent = root["consent"]!.AsObject();
        consent["ack_personal_data"] = true;
        consent["ack_internal_rules"] = true;
        consent["benefits"] = "Вигадана пільга";
        if (flag is { } f) consent["has_benefits"] = f;
        V3.CheckAll(root, Docs).Select(i => i.Path).ShouldBe(["consent.benefits"]);
        V3.CheckSection(QuestionnaireTemplate.V3.Section("consent")!, consent, root, strict: false).IsValid.ShouldBeTrue();

        consent["has_benefits"] = true;
        V3.CheckAll(root, Docs).ShouldBeEmpty();
    }

    [Fact]
    public void Stamp_consent_records_text_versions_for_v3_only()
    {
        var at = new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);
        var v3 = new JsonObject();
        QuestionnaireData.StampConsent(v3, 3, at);
        var meta = QuestionnaireData.ConsentMeta(v3)!;
        meta["notice_version"]!.GetValue<string>().ShouldBe(ConsentTexts.NoticeVersion);
        meta["ack_personal_data_version"]!.GetValue<string>().ShouldBe(ConsentTexts.AckPersonalDataVersion);
        meta["ack_internal_rules_version"]!.GetValue<string>().ShouldBe(ConsentTexts.AckInternalRulesVersion);

        var v2 = new JsonObject();
        QuestionnaireData.StampConsent(v2, 2, at);
        QuestionnaireData.ConsentMeta(v2)!.ContainsKey("notice_version").ShouldBeFalse();
        QuestionnaireData.ConsentMeta(v2)!["template_version"]!.GetValue<int>().ShouldBe(2);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Personal_sheet_has_marital_status_but_no_family_criminal_details_or_references(int version)
    {
        var root = FullRoot();
        root["personal"]!["criminal_record"] = "yes";
        root["personal"]!["criminal_details"] = "Вигадані відомості";
        root["experience"] = JsonNode.Parse("""{ "jobs": [ { "started_on": "2013-01-01", "employer": "ТОВ", "position": "М", "reference_name": "Рекомендодавець" } ] }""");
        root["family"] = JsonNode.Parse("""{ "family": [ { "relation": "spouse", "full_name": "Шевченко Оксана" } ], "verification_consent": true }""");
        root["consent"]!["has_benefits"] = true;
        root["consent"]!["benefits"] = "Вигадана пільга";

        var sheet = QuestionnaireData.PersonalSheet(QuestionnaireTemplate.For(version), root);

        sheet["personal"]!["marital_status"].ShouldNotBeNull();
        sheet["personal"]!.AsObject().ContainsKey("criminal_details").ShouldBeFalse();
        sheet["personal"]!.AsObject().ContainsKey("criminal_record").ShouldBeFalse();
        sheet.ContainsKey("family").ShouldBeFalse();
        sheet["experience"]!["jobs"]![0]!["employer"]!.GetValue<string>().ShouldBe("ТОВ");
        sheet["experience"]!["jobs"]![0]!.AsObject().ContainsKey("reference_name").ShouldBeFalse();
        sheet.ToJsonString().ShouldNotContain("Шевченко Оксана");
        sheet.ToJsonString().ShouldNotContain("Вигадані відомості");
        // Пільги — лише у v3 (у v1/v2 такого поля немає, навіть якщо в даних щось лежить).
        if (version >= 3) sheet["consent"]!["benefits"]!.GetValue<string>().ShouldBe("Вигадана пільга");
        else sheet.ToJsonString().ShouldNotContain("Вигадана пільга");
        // Проєкція не змінює вхід.
        root["family"].ShouldNotBeNull();
    }

    [Fact]
    public void Personal_sheet_never_includes_security_only_fields()
    {
        foreach (var t in new[] { QuestionnaireTemplate.V1, QuestionnaireTemplate.V2, QuestionnaireTemplate.V3 })
        {
            t.Sections.Where(s => s.SecurityOnly).SelectMany(s => QuestionnaireTemplate.Walk(s.Fields)).ShouldAllBe(f => !f.PersonalSheet);
            t.Sections.SelectMany(s => QuestionnaireTemplate.Walk(s.Fields)).Where(f => f.SecurityOnly).ShouldAllBe(f => !f.PersonalSheet);
        }
    }
}
