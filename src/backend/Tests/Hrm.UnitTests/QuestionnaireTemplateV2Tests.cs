using System.Text.Json.Nodes;
using Hrm.Modules.CandidatePortal.Domain;
using Shouldly;

namespace Hrm.UnitTests;

/// <summary>Шаблон анкети v2 (TDD questionnaire-fields-v2, PR 1) і зворотна сумісність з v1.</summary>
public class QuestionnaireTemplateV2Tests
{
    private static readonly DateOnly Today = new(2026, 12, 14);
    private static readonly QuestionnaireChecker V2 = new(QuestionnaireTemplate.V2, Today);
    private static readonly QuestionnaireChecker V1 = new(QuestionnaireTemplate.V1, Today);

    private static JsonObject FullRoot()
    {
        var root = QuestionnaireTemplateTests.ValidRoot();
        root["personal"] = QuestionnaireTemplateTests.ValidPersonal();
        return root;
    }

    private static TemplateField Item(QuestionnaireTemplate t, string section, string list, string key) =>
        t.Section(section)!.Fields.First(f => f.Key == list).Items!.First(f => f.Key == key);

    [Fact]
    public void Current_version_is_3_and_For_returns_template_of_version()
    {
        QuestionnaireTemplate.CurrentVersion.ShouldBe(3);
        QuestionnaireTemplate.For(3).ShouldBeSameAs(QuestionnaireTemplate.V3);
        QuestionnaireTemplate.For(1).ShouldBeSameAs(QuestionnaireTemplate.V1);
        QuestionnaireTemplate.For(2).ShouldBeSameAs(QuestionnaireTemplate.V2);
        QuestionnaireTemplate.V2.Version.ShouldBe(2);
        Should.Throw<ArgumentOutOfRangeException>(() => QuestionnaireTemplate.For(99));
    }

    [Fact]
    public void V2_adds_new_optional_fields_with_access_per_tdd()
    {
        var t = QuestionnaireTemplate.V2;
        Item(t, "experience", "jobs", "employer_activity").MaxLength.ShouldBe(300);
        Item(t, "experience", "jobs", "reference_position").MaxLength.ShouldBe(300);
        Item(t, "education", "education", "qualification").Type.ShouldBe(FieldType.Text);
        Item(t, "education", "education", "diploma_date").Format.ShouldBe("past_date");
        var degrees = t.Section("education")!.Fields.First(f => f.Key == "degrees");
        degrees.MaxItems.ShouldBe(5);
        degrees.Items!.Select(f => f.Key).ShouldBe(["kind", "title", "year", "document", "document_date"]);
        t.Section("education")!.Fields.First(f => f.Key == "works").Type.ShouldBe(FieldType.TextArea);
        Item(t, "family", "family", "position").Type.ShouldBe(FieldType.Text);
        Item(t, "family", "family", "phone").Protected.ShouldBeTrue();
        Item(t, "family", "gaps", "kind").Options!.Select(o => o.Value).ShouldBe(["work", "study"]);
        t.Section("family")!.Fields.First(f => f.Key == "no_gaps").ConflictsWith.ShouldBe("gaps");
        t.Section("family")!.SecurityOnly.ShouldBeTrue();

        // Q-305: нові поля необов'язкові (списки-верхнього рівня теж).
        string[] newKeys = ["employer_activity", "reference_position", "qualification", "diploma_date", "degrees", "works", "position", "phone", "kind", "no_gaps"];
        var v1Keys = QuestionnaireTemplate.V1.Sections.SelectMany(s => QuestionnaireTemplate.Walk(s.Fields)).Select(f => f.Key).ToHashSet();
        foreach (var section in t.Sections)
            foreach (var f in section.Fields)
                if (newKeys.Contains(f.Key) && !v1Keys.Contains(f.Key)) f.Required.ShouldBeFalse(f.Key);
        foreach (var key in new[] { "employer_activity", "reference_position", "qualification", "diploma_date" })
            t.Sections.SelectMany(s => QuestionnaireTemplate.Walk(s.Fields)).First(f => f.Key == key).Required.ShouldBeFalse(key);
    }

    [Fact]
    public void V1_template_is_unchanged()
    {
        var t = QuestionnaireTemplate.V1;
        t.Section("education")!.Fields.Select(f => f.Key).ShouldBe(["education"]);
        t.Section("family")!.Fields.Select(f => f.Key).ShouldBe(["family", "gaps", "verification_consent"]);
        Item(t, "experience", "jobs", "reference_phone").ShouldNotBeNull();
        t.Section("experience")!.Fields[0].Items!.ShouldNotContain(f => f.Key == "employer_activity");
    }

    [Fact]
    public void V1_questionnaire_passes_both_v1_and_v2_validation()
    {
        V1.CheckAll(FullRoot(), new HashSet<string> { "tax_id", "id_card" }).ShouldBeEmpty();
        V2.CheckAll(FullRoot(), new HashSet<string> { "tax_id", "id_card" }).ShouldBeEmpty();
    }

    [Fact]
    public void V2_fields_are_unknown_for_v1_questionnaire()
    {
        var jobs = JsonNode.Parse("""{ "jobs": [ { "started_on": "2013-01-01", "employer": "ТОВ", "position": "М", "employer_activity": "Агро" } ] }""");
        V1.CheckSection(QuestionnaireTemplate.V1.Section("experience")!, jobs, null, strict: false).Issues
            .ShouldContain(i => i.Path == "experience.jobs[0].employer_activity");
        V2.CheckSection(QuestionnaireTemplate.V2.Section("experience")!, jobs, null, strict: false).IsValid.ShouldBeTrue();
    }

    [Fact]
    public void V2_full_questionnaire_with_new_fields_is_valid()
    {
        var root = FullRoot();
        root["education"] = JsonNode.Parse("""
            { "education": [ { "institution": "КНУ", "city": "Київ", "specialty": "Економіка", "study_form": "full_time", "started_on": "2008-09-01",
                "qualification": "Економіст", "diploma_date": "2013-06-30" } ],
              "degrees": [ { "kind": "degree", "title": "Кандидат економічних наук", "year": "2018", "document": "ДК 123", "document_date": "2018-05-01" } ],
              "works": "Стаття про агрологістику" }
            """);
        root["family"] = JsonNode.Parse("""
            { "verification_consent": true, "no_gaps": true,
              "family": [ { "relation": "spouse", "full_name": "Шевченко Оксана", "position": "Бухгалтер", "phone": "+380501112233" } ] }
            """);
        V2.CheckAll(root, new HashSet<string> { "tax_id", "id_card" }).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("1899")]
    [InlineData("2027")]
    [InlineData("18")]
    [InlineData("abcd")]
    public void Degree_year_is_four_digits_not_in_future(string year)
    {
        var data = JsonNode.Parse($$"""{ "degrees": [ { "kind": "title", "title": "Доцент", "year": "{{year}}" } ] }""");
        V2.CheckSection(QuestionnaireTemplate.V2.Section("education")!, data, null, strict: false).Issues
            .ShouldContain(i => i.Path == "education.degrees[0].year");
    }

    [Fact]
    public void No_gaps_conflicts_with_filled_gaps()
    {
        var section = QuestionnaireTemplate.V2.Section("family")!;
        var both = JsonNode.Parse("""{ "no_gaps": true, "gaps": [ { "kind": "study", "from": "2020-01-01", "to": "2020-03-01", "reason": "Курси" } ] }""");
        V2.CheckSection(section, both, null, strict: false).Issues.ShouldContain(i => i.Path == "family.no_gaps");

        var onlyFlag = JsonNode.Parse("""{ "no_gaps": true }""");
        V2.CheckSection(section, onlyFlag, null, strict: false).IsValid.ShouldBeTrue();
        var flagOff = JsonNode.Parse("""{ "no_gaps": false, "gaps": [ { "kind": "work", "from": "2020-01-01", "to": "2020-03-01", "reason": "Пошук" } ] }""");
        V2.CheckSection(section, flagOff, null, strict: false).IsValid.ShouldBeTrue();
    }

    [Fact]
    public void Gap_kind_accepts_only_work_or_study()
    {
        var data = JsonNode.Parse("""{ "gaps": [ { "kind": "vacation", "from": "2020-01-01", "to": "2020-03-01", "reason": "x" } ] }""");
        V2.CheckSection(QuestionnaireTemplate.V2.Section("family")!, data, null, strict: false).Issues
            .ShouldContain(i => i.Path == "family.gaps[0].kind");
    }
}
