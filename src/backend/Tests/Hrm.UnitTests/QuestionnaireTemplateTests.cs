using System.Text.Json;
using System.Text.Json.Nodes;
using Hrm.Modules.CandidatePortal.Domain;
using Hrm.Platform.Security;
using Shouldly;

namespace Hrm.UnitTests;

public class QuestionnaireTemplateTests
{
    private static readonly DateOnly Today = new(2026, 12, 9);
    private static readonly QuestionnaireChecker Checker = new(QuestionnaireTemplate.V1, Today);

    /// <summary>Вигаданий РНОКПП із вірною контрольною цифрою (для тестів).</summary>
    public static string TaxId(string first9)
    {
        int[] weights = [-1, 5, 7, 9, 4, 6, 10, 5, 7];
        var sum = first9.Select((c, i) => (c - '0') * weights[i]).Sum();
        return first9 + (((sum % 11) + 11) % 11 % 10);
    }

    public static JsonObject ValidPersonal() => JsonNode.Parse($$"""
        {
          "last_name": "Шевченко", "first_name": "Тарас", "middle_name": "Григорович",
          "birth_date": "1990-03-09", "birth_place": "м. Київ", "gender": "male", "marital_status": "married",
          "citizenship": "Україна", "registration_address": "м. Київ, вул. Тестова, 1", "residence_address": "м. Київ, вул. Тестова, 1",
          "criminal_record": "no", "phone_mobile": "+380501234567", "email": "taras@example.test",
          "passport_type": "id_card", "passport_number": "123456789",
          "passport_issued_by": "1234", "passport_issued_on": "2020-01-15", "tax_id": "{{TaxId("300000000")}}"
        }
        """)!.AsObject();

    public static JsonObject ValidRoot() => JsonNode.Parse("""
        {
          "header": { "vacancy": "Менеджер з продажу", "department": "Відділ продажів" },
          "education": { "education": [ { "institution": "КНУ", "city": "Київ", "specialty": "Економіка", "study_form": "full_time", "started_on": "2008-09-01" } ] },
          "experience": { "jobs": [ { "started_on": "2013-01-01", "employer": "ТОВ Тест", "position": "Менеджер", "edrpou": "12345678" } ] },
          "family": { "verification_consent": true, "family": [ { "relation": "spouse", "full_name": "Шевченко Оксана" } ] },
          "consent": { "personal_data_consent": true, "accuracy_confirmed": true, "signature_name": "Шевченко Тарас" }
        }
        """)!.AsObject();

    private static JsonObject FullRoot()
    {
        var root = ValidRoot();
        root["personal"] = ValidPersonal();
        return root;
    }

    [Fact]
    public void Template_v1_has_all_required_sections_and_unique_keys()
    {
        var template = QuestionnaireTemplate.V1;

        template.Version.ShouldBe(1);
        template.Sections.Select(s => s.Id).ShouldBe(["header", "personal", "education", "experience", "family", "consent", "documents"]);
        template.Sections.Where(s => s.SecurityOnly).Select(s => s.Id).ShouldBe(["family"]);
        foreach (var section in template.Sections)
        {
            section.Fields.Select(f => f.Key).ShouldBeUnique($"{section.Id}: ключі полів");
            foreach (var field in QuestionnaireTemplate.Walk(section.Fields).Where(f => f.Type == FieldType.Select))
                field.Options.ShouldNotBeNull($"{section.Id}.{field.Key}: select без варіантів");
        }
        // Поля з паспортними даними, РНОКПП, датою народження й адресами шифруються.
        var personal = template.Section("personal")!.Fields.ToDictionary(f => f.Key);
        new[] { "birth_date", "registration_address", "residence_address", "passport_series", "passport_number", "tax_id" }
            .ShouldAllBe(k => personal[k].Protected);
    }

    [Fact]
    public void Template_serializes_for_the_frontend()
    {
        var json = JsonSerializer.Serialize(QuestionnaireTemplate.V1, new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
        });

        json.ShouldContain("\"version\":1");
        json.ShouldContain("\"securityOnly\":true");
        json.ShouldContain("\"type\":\"list\"");
    }

    [Fact]
    public void A_complete_questionnaire_passes_final_validation()
    {
        var issues = Checker.CheckAll(FullRoot(), new HashSet<string> { "id_card", "tax_id" });

        issues.ShouldBeEmpty(string.Join("; ", issues.Select(i => $"{i.Path}: {i.Message}")));
    }

    [Fact]
    public void Final_validation_reports_missing_required_fields_sections_and_documents()
    {
        var issues = Checker.CheckAll(new JsonObject(), new HashSet<string>());

        var paths = issues.Select(i => i.Path).ToList();
        paths.ShouldContain("personal.last_name");
        paths.ShouldContain("personal.tax_id");
        paths.ShouldContain("education.education");
        paths.ShouldContain("family.verification_consent");
        paths.ShouldContain("consent.personal_data_consent");
        paths.ShouldContain("documents.tax_id");
        // Тип документа ще не обрано: паспорт чи ID-картку вимагати нема з чого.
        paths.ShouldNotContain("documents.passport");
    }

    [Fact]
    public void Required_document_depends_on_the_passport_type()
    {
        var paper = FullRoot();
        paper["personal"]!["passport_type"] = "paper";
        paper["personal"]!["passport_series"] = "АА";
        paper["personal"]!["passport_number"] = "123456";

        var issues = Checker.CheckAll(paper, new HashSet<string> { "id_card", "tax_id" });

        issues.Select(i => i.Path).ShouldBe(["documents.passport"]);
    }

    [Fact]
    public void Draft_validation_does_not_require_fields_but_checks_formats()
    {
        var personal = QuestionnaireTemplate.V1.Section("personal")!;

        var empty = Checker.CheckSection(personal, new JsonObject(), null, strict: false);
        var bad = Checker.CheckSection(personal, JsonNode.Parse("""{ "tax_id": "123", "email": "x", "birth_date": "2030-01-01" }"""), null, strict: false);

        empty.IsValid.ShouldBeTrue();
        bad.Issues.Select(i => i.Path).ShouldBe(["personal.email", "personal.tax_id", "personal.birth_date"], ignoreOrder: true);
    }

    [Fact]
    public void Unknown_fields_wrong_types_and_oversized_values_are_rejected()
    {
        var personal = QuestionnaireTemplate.V1.Section("personal")!;

        var result = Checker.CheckSection(personal, JsonNode.Parse($$"""
            { "hack": 1, "last_name": 5, "first_name": "{{new string('я', 101)}}", "gender": "robot", "phone_mobile": "abc" }
            """), null, strict: false);

        result.Issues.Select(i => i.Path).ShouldBe(
            ["personal.hack", "personal.last_name", "personal.first_name", "personal.gender", "personal.phone_mobile"], ignoreOrder: true);
        result.Data.Count.ShouldBe(0);
    }

    [Fact]
    public void Strings_are_trimmed_and_empty_values_dropped()
    {
        var personal = QuestionnaireTemplate.V1.Section("personal")!;

        var result = Checker.CheckSection(personal, JsonNode.Parse("""{ "last_name": "  Іваненко  ", "first_name": "   ", "middle_name": "" }"""), null, strict: false);

        result.IsValid.ShouldBeTrue();
        result.Data.Count.ShouldBe(1);
        result.Data["last_name"]!.GetValue<string>().ShouldBe("Іваненко");
    }

    [Fact]
    public void Conditional_fields_become_required()
    {
        var personal = QuestionnaireTemplate.V1.Section("personal")!;
        var data = ValidPersonal();
        data["criminal_record"] = "yes";
        data["passport_type"] = "paper";
        data["passport_number"] = "123456";

        var issues = Checker.CheckSection(personal, data, null, strict: true).Issues.Select(i => i.Path).ToList();

        issues.ShouldBe(["personal.criminal_details", "personal.passport_series"], ignoreOrder: true);
    }

    [Fact]
    public void Checkbox_consents_must_be_true_on_submit()
    {
        var consent = QuestionnaireTemplate.V1.Section("consent")!;

        var issues = Checker.CheckSection(consent,
            JsonNode.Parse("""{ "personal_data_consent": false, "accuracy_confirmed": true, "signature_name": "Іван" }"""), null, strict: true).Issues;

        issues.Select(i => i.Path).ShouldBe(["consent.personal_data_consent"]);
    }

    [Fact]
    public void Lists_check_each_item_and_the_limits()
    {
        var experience = QuestionnaireTemplate.V1.Section("experience")!;
        var tooMany = new JsonArray(Enumerable.Range(0, 21).Select(_ => (JsonNode)new JsonObject { ["employer"] = "A" }).ToArray());

        var items = Checker.CheckSection(experience, JsonNode.Parse("""{ "jobs": [ { "employer": "ТОВ" } ] }"""), null, strict: true).Issues;
        var many = Checker.CheckSection(experience, new JsonObject { ["jobs"] = tooMany }, null, strict: false).Issues;

        items.Select(i => i.Path).ShouldBe(["experience.jobs[0].started_on", "experience.jobs[0].position"], ignoreOrder: true);
        many.Select(i => i.Path).ShouldBe(["experience.jobs"]);
    }

    [Theory]
    [InlineData("1234567890", false)]
    [InlineData("123", false)]
    [InlineData("abcdefghij", false)]
    [InlineData("", false)]
    public void Tax_id_rejects_wrong_checksum_and_shape(string value, bool expected) =>
        FieldFormats.IsTaxId(value).ShouldBe(expected);

    [Theory]
    [InlineData("300000000")]
    [InlineData("123456789")]
    [InlineData("000000001")]
    [InlineData("999999999")]
    public void Tax_id_accepts_a_correct_checksum(string first9) => FieldFormats.IsTaxId(TaxId(first9)).ShouldBeTrue();

    [Theory]
    [InlineData("АА", true)]
    [InlineData("ЄІ", true)]
    [InlineData("aa", false)]
    [InlineData("А", false)]
    [InlineData("ААА", false)]
    [InlineData("12", false)]
    public void Passport_series_is_two_ukrainian_capitals(string value, bool expected) =>
        FieldFormats.IsPassportSeries(value).ShouldBe(expected);

    [Theory]
    [InlineData("123456", "paper", true)]
    [InlineData("123456789", "paper", false)]
    [InlineData("123456789", "id_card", true)]
    [InlineData("123456", "id_card", false)]
    [InlineData("12345", null, false)]
    public void Passport_number_depends_on_the_document_type(string value, string? type, bool expected) =>
        FieldFormats.IsPassportNumber(value, type).ShouldBe(expected);

    [Theory]
    [InlineData("+380501234567", true)]
    [InlineData("050 123-45-67", true)]
    [InlineData("(044) 123 45 67", true)]
    [InlineData("12345", false)]
    [InlineData("+38050123456789012345", false)]
    [InlineData("050abc4567", false)]
    public void Phone_numbers(string value, bool expected) => FieldFormats.IsPhone(value).ShouldBe(expected);

    [Fact]
    public void Birth_date_requires_a_plausible_age()
    {
        var personal = QuestionnaireTemplate.V1.Section("personal")!;

        Checker.CheckSection(personal, new JsonObject { ["birth_date"] = "2015-01-01" }, null, false).IsValid.ShouldBeFalse();
        Checker.CheckSection(personal, new JsonObject { ["birth_date"] = "1900-01-01" }, null, false).IsValid.ShouldBeFalse();
        Checker.CheckSection(personal, new JsonObject { ["birth_date"] = "1995-06-30" }, null, false).IsValid.ShouldBeTrue();
        Checker.CheckSection(personal, new JsonObject { ["birth_date"] = "1995-6-3" }, null, false).IsValid.ShouldBeFalse();
    }

    [Fact]
    public void Protected_fields_are_encrypted_and_restored_including_inside_lists()
    {
        var protector = new FieldProtector(new FieldProtectionOptions
        {
            FieldKey = Convert.ToBase64String(new byte[32].Select((_, i) => (byte)(i + 3)).ToArray()),
            BlindIndexKey = Convert.ToBase64String(new byte[32].Select((_, i) => (byte)(i + 9)).ToArray())
        });
        var personalSection = QuestionnaireTemplate.V1.Section("personal")!;
        var familySection = QuestionnaireTemplate.V1.Section("family")!;
        var personal = ValidPersonal();
        var family = JsonNode.Parse("""{ "family": [ { "relation": "child", "full_name": "Шевченко Іван", "birth_date": "2015-05-05", "residence": "м. Львів" } ] }""")!.AsObject();

        var id = Guid.CreateVersion7();
        var storedPersonal = QuestionnaireData.ProtectSection(personalSection, personal, protector, id);
        var storedFamily = QuestionnaireData.ProtectSection(familySection, family, protector, id);

        // Захищені поля — шифротекст, решта — відкритий текст.
        storedPersonal["last_name"]!.GetValue<string>().ShouldBe("Шевченко");
        foreach (var key in new[] { "birth_date", "registration_address", "residence_address", "passport_number", "tax_id" })
        {
            var value = storedPersonal[key]!.GetValue<string>();
            protector.IsProtected(value).ShouldBeTrue(key);
            value.ShouldNotBe(personal[key]!.GetValue<string>());
        }
        var child = storedFamily["family"]![0]!.AsObject();
        protector.IsProtected(child["birth_date"]!.GetValue<string>()).ShouldBeTrue();
        protector.IsProtected(child["residence"]!.GetValue<string>()).ShouldBeTrue();
        child["full_name"]!.GetValue<string>().ShouldBe("Шевченко Іван");
        storedPersonal.ToJsonString().ShouldNotContain(personal["tax_id"]!.GetValue<string>());
        storedFamily.ToJsonString().ShouldNotContain("м. Львів");

        QuestionnaireData.RevealSection(personalSection, storedPersonal, protector, id).ToJsonString().ShouldBe(personal.ToJsonString());
        QuestionnaireData.RevealSection(familySection, storedFamily, protector, id).ToJsonString().ShouldBe(family.ToJsonString());

        // Шифротекст прив'язаний до анкети й поля: в іншій анкеті чи іншому полі не розшифровується.
        Should.Throw<System.Security.Cryptography.CryptographicException>(() =>
            QuestionnaireData.RevealSection(personalSection, storedPersonal, protector, Guid.CreateVersion7()));
        var swapped = storedPersonal.DeepClone().AsObject();
        swapped["registration_address"] = storedPersonal["tax_id"]!.DeepClone();
        Should.Throw<System.Security.Cryptography.CryptographicException>(() =>
            QuestionnaireData.RevealSection(personalSection, swapped, protector, id));
    }

    [Fact]
    public void Changed_paths_point_at_the_corrected_leaves()
    {
        var before = JsonNode.Parse("""{ "a": "1", "b": [ { "c": "x" }, { "c": "y" } ], "d": "same" }""");
        var after = JsonNode.Parse("""{ "a": "2", "b": [ { "c": "x" }, { "c": "z" }, { "c": "n" } ], "d": "same" }""");

        QuestionnaireData.ChangedPaths("s", before, after).ShouldBe(["s.a", "s.b[1].c", "s.b[2]"], ignoreOrder: true);
    }
}
