using System.Net;
using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>
/// Шаблон анкети v2 (TDD questionnaire-fields-v2, PR 1): нові поля, доступ на рівні полів (ADR-0028), пакет 1С,
/// зворотна сумісність анкет v1. Кадровик не бачить розділу IV (зокрема посади й телефону родичів, рішення Q-307);
/// служба безпеки — бачить.
/// </summary>
public sealed partial class PortalTests
{
    private const string RelativePhone = "+380671112233";
    private const string RelativePosition = "Вигадана посада родича";

    private async Task FillV2AndSubmit(HttpClient http, Flow f)
    {
        (await Save(http, "header", new { vacancy = "Менеджер з продажу" })).EnsureSuccessStatusCode();
        (await Save(http, "personal", Personal(f.Email))).EnsureSuccessStatusCode();
        var education = await Save(http, "education", new
        {
            education = new[] { new { institution = "КНУ", city = "Київ", specialty = "Економіка", study_form = "full_time", started_on = "2008-09-01",
                qualification = "Економіст-аналітик", diploma_date = "2013-06-30" } },
            degrees = new[] { new { kind = "degree", title = "Кандидат економічних наук", year = "2018", document = "ДК 000123", document_date = "2018-05-01" } },
            works = "Вигадана стаття про логістику"
        });
        education.StatusCode.ShouldBe(HttpStatusCode.OK, await education.Content.ReadAsStringAsync());
        (await Save(http, "experience", new
        {
            jobs = new[] { new { started_on = "2014-01-01", employer = "ТОВ Вигадка", position = "Аналітик", employer_activity = "Зернова логістика",
                reference_position = "Начальник відділу" } }
        })).EnsureSuccessStatusCode();
        var family = await Save(http, "family", new
        {
            family = new[] { new { relation = "spouse", full_name = "Кандидатенко Марія", position = RelativePosition, phone = RelativePhone } },
            gaps = new[] { new { kind = "study", from = "2013-07-01", to = "2013-12-31", reason = "Курси" } },
            verification_consent = true
        });
        family.StatusCode.ShouldBe(HttpStatusCode.OK, await family.Content.ReadAsStringAsync());
        (await Save(http, "consent", new { personal_data_consent = true, accuracy_confirmed = true, signature_name = "Кандидатенко І. П." })).EnsureSuccessStatusCode();
        await Upload(http, "id_card");
        await Upload(http, "tax_id");
        var submit = await http.PostAsync($"{Pub}/submit", null);
        submit.StatusCode.ShouldBe(HttpStatusCode.OK, await submit.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task V2_fields_hr_admin_never_sees_section_four_security_does_and_1c_package_has_new_fields_only()
    {
        var f = await Start();
        // Нові анкети — v3 (PR 2); анкета v2 лишається v2 й працює як раніше.
        await fx.Exec($"update portal.questionnaire set template_version = 2 where id = '{f.Questionnaire}'");
        var http = await Login(f);
        var mine = await http.GetAsync(Pub);
        JsonNode.Parse(await mine.Content.ReadAsStringAsync())!["templateVersion"]!.GetValue<int>().ShouldBe(2);

        // «Перерв не було» разом із періодами — суперечність.
        var conflict = await Save(http, "family", new { no_gaps = true, gaps = new[] { new { kind = "work", from = "2013-07-01", to = "2013-12-31", reason = "x" } } });
        conflict.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        await FillV2AndSubmit(http, f);

        // Телефон родича — Protected: у БД шифротекст.
        var raw = await fx.Sql<string>($"select data::text as \"Value\" from portal.questionnaire where id = '{f.Questionnaire}'");
        raw.ShouldNotContain(RelativePhone);

        // hr_admin: кадрові поля v2 є, розділу IV (склад родини, посада й телефон родича, перерви) немає.
        var hr = await f.S.Hr.Read<JsonNode>(await f.S.Hr.Get($"{Api}/questionnaires/{f.Questionnaire}"));
        hr["templateVersion"]!.GetValue<int>().ShouldBe(2);
        hr["data"]!["experience"]!["jobs"]![0]!["employer_activity"]!.GetValue<string>().ShouldBe("Зернова логістика");
        hr["data"]!["experience"]!["jobs"]![0]!["reference_position"]!.GetValue<string>().ShouldBe("Начальник відділу");
        hr["data"]!["education"]!["degrees"]![0]!["title"]!.GetValue<string>().ShouldBe("Кандидат економічних наук");
        hr["data"]!["education"]!["education"]![0]!["qualification"]!.GetValue<string>().ShouldBe("Економіст-аналітик");
        hr["data"]!["family"].ShouldBeNull();
        var hrText = hr.ToJsonString();
        foreach (var secret in new[] { RelativePhone, RelativePosition, "Кандидатенко Марія", "Курси" }) hrText.ShouldNotContain(secret);

        // Служба безпеки бачить нові поля IV.
        var security = fx.ClientFor(await fx.CreateUser("security", ScopeKind.All, null));
        var section = await security.Read<JsonNode>(await security.Get($"{Api}/questionnaires/{f.Questionnaire}/security"));
        section["data"]!["family"]![0]!["position"]!.GetValue<string>().ShouldBe(RelativePosition);
        section["data"]!["family"]![0]!["phone"]!.GetValue<string>().ShouldBe(RelativePhone);
        section["data"]!["gaps"]![0]!["kind"]!.GetValue<string>().ShouldBe("study");

        // Шаблон за версією: v1 і v2 доступні, невідома — 404.
        (await f.S.Hr.Read<JsonNode>(await f.S.Hr.Get($"{Api}/questionnaires/template?version=1")))["version"]!.GetValue<int>().ShouldBe(1);
        (await security.Read<JsonNode>(await security.Get($"{Api}/security/template?version=2")))["version"]!.GetValue<int>().ShouldBe(2);
        (await f.S.Hr.Get($"{Api}/questionnaires/template?version=9")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Пакет 1С: нові кадрові поля є, розділу IV і посади рекомендодавця немає.
        (await f.S.Hr.Post($"{Api}/questionnaires/{f.Questionnaire}/verify")).EnsureSuccessStatusCode();
        var json = JsonNode.Parse(await (await f.S.Hr.Get($"{Api}/questionnaires/{f.Questionnaire}/export?format=json")).Content.ReadAsStringAsync())!;
        json["templateVersion"]!.GetValue<int>().ShouldBe(2);
        json["employment"]![0]!["employerActivity"]!.GetValue<string>().ShouldBe("Зернова логістика");
        json["employment"]![0]!.AsObject().ContainsKey("referencePosition").ShouldBeFalse();
        json["education"]![0]!["qualification"]!.GetValue<string>().ShouldBe("Економіст-аналітик");
        json["education"]![0]!["diplomaDate"]!.GetValue<string>().ShouldBe("2013-06-30");
        json["degrees"]![0]!["kind"]!.GetValue<string>().ShouldBe("degree");
        json["degrees"]![0]!["year"]!.GetValue<string>().ShouldBe("2018");
        var jsonText = json.ToJsonString();
        foreach (var secret in new[] { RelativePhone, RelativePosition, "Кандидатенко Марія", "Начальник відділу" }) jsonText.ShouldNotContain(secret);
        using var book = new ClosedXML.Excel.XLWorkbook(new MemoryStream(await (await f.S.Hr.Get($"{Api}/questionnaires/{f.Questionnaire}/export?format=xlsx")).Content.ReadAsByteArrayAsync()));
        book.Worksheets.Select(w => w.Name).ShouldContain("Наукові ступені");
        var cells = book.Worksheets.SelectMany(w => w.CellsUsed()).Select(c => c.GetString()).ToList();
        cells.ShouldContain("Науковий ступінь");
        cells.ShouldNotContain(RelativePosition);
        cells.ShouldNotContain(RelativePhone);
    }

    [Fact]
    public async Task V1_questionnaire_stays_v1_readable_editable_and_exportable()
    {
        var f = await Start();
        await fx.Exec($"update portal.questionnaire set template_version = 1 where id = '{f.Questionnaire}'");
        var http = await Login(f);
        JsonNode.Parse(await (await http.GetAsync(Pub)).Content.ReadAsStringAsync())!["templateVersion"]!.GetValue<int>().ShouldBe(1);
        var template = JsonNode.Parse(await (await http.GetAsync($"{Pub}/template?version=1")).Content.ReadAsStringAsync())!;
        template["version"]!.GetValue<int>().ShouldBe(1);

        // Поля v2 для анкети v1 — невідомі.
        var v2Field = await Save(http, "experience", new { jobs = new[] { new { started_on = "2014-01-01", employer = "ТОВ", position = "А", employer_activity = "x" } } });
        v2Field.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        await FillAndSubmit(http, f, version: 1);
        var hr = await f.S.Hr.Read<JsonNode>(await f.S.Hr.Get($"{Api}/questionnaires/{f.Questionnaire}"));
        hr["templateVersion"]!.GetValue<int>().ShouldBe(1);
        (await f.S.Hr.Put($"{Api}/questionnaires/{f.Questionnaire}/sections/personal", new { data = Personal(f.Email) })).EnsureSuccessStatusCode();
        (await f.S.Hr.Post($"{Api}/questionnaires/{f.Questionnaire}/verify")).EnsureSuccessStatusCode();
        var json = JsonNode.Parse(await (await f.S.Hr.Get($"{Api}/questionnaires/{f.Questionnaire}/export?format=json")).Content.ReadAsStringAsync())!;
        json["templateVersion"]!.GetValue<int>().ShouldBe(1);
        json["degrees"]!.AsArray().Count.ShouldBe(0);
        json["education"]![0]!["qualification"].ShouldBeNull();
    }
}
