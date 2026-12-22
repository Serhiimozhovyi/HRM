using System.Net;
using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>
/// Шаблон анкети v3 (TDD questionnaire-fields-v2, PR 2): ознайомлення §17 з версією тексту при підписі, пільги (позначка +
/// зашифрований текст, Q-308), «Особовий листок» для кадровика — проєкція без розділу IV (Q-307).
/// </summary>
public sealed partial class PortalTests
{
    private const string Benefits = "Вигадана пільга: учасник бойових дій, посвідчення АА 000000";

    [Fact]
    public async Task V3_acknowledgements_are_required_versions_stored_with_signature_benefits_encrypted()
    {
        var f = await Start();
        var http = await Login(f);
        JsonNode.Parse(await (await http.GetAsync(Pub)).Content.ReadAsStringAsync())!["templateVersion"]!.GetValue<int>().ShouldBe(3);

        // Без ознайомлень анкета не надсилається.
        (await Save(http, "consent", new { personal_data_consent = true, accuracy_confirmed = true, signature_name = "Кандидатенко І. П." })).EnsureSuccessStatusCode();
        await FillAndSubmitExpecting(http, f, HttpStatusCode.BadRequest);

        (await Save(http, "consent", Consent(3, true, Benefits))).EnsureSuccessStatusCode();
        var submit = await http.PostAsync($"{Pub}/submit", null);
        submit.StatusCode.ShouldBe(HttpStatusCode.OK, await submit.Content.ReadAsStringAsync());

        // Пільги — шифротекст у БД; версії текстів — у consent_meta разом із часом підпису.
        var raw = await fx.Sql<string>($"select data::text as \"Value\" from portal.questionnaire where id = '{f.Questionnaire}'");
        raw.ShouldNotContain("учасник бойових дій");
        var meta = JsonNode.Parse(raw)!["consent_meta"]!;
        meta["template_version"]!.GetValue<int>().ShouldBe(3);
        meta["notice_version"]!.GetValue<string>().ShouldNotBeNullOrEmpty();
        meta["ack_personal_data_version"]!.GetValue<string>().ShouldNotBeNullOrEmpty();
        meta["ack_internal_rules_version"]!.GetValue<string>().ShouldNotBeNullOrEmpty();
        meta["signed_at"].ShouldNotBeNull();

        // Шаблон v3 показує текст повідомлення про наслідки в розділі V.
        var template = JsonNode.Parse(await (await http.GetAsync($"{Pub}/template?version=3")).Content.ReadAsStringAsync())!;
        template["sections"]!.AsArray().First(s => s!["id"]!.GetValue<string>() == "consent")!["description"]!.GetValue<string>().ShouldNotBeNullOrEmpty();
    }

    private async Task FillAndSubmitExpecting(HttpClient http, Flow f, HttpStatusCode expected)
    {
        (await Save(http, "header", new { vacancy = "Менеджер з продажу" })).EnsureSuccessStatusCode();
        (await Save(http, "personal", Personal(f.Email))).EnsureSuccessStatusCode();
        (await Save(http, "education", new
        {
            education = new[] { new { institution = "КНУ", city = "Київ", specialty = "Економіка", study_form = "full_time", started_on = "2008-09-01" } }
        })).EnsureSuccessStatusCode();
        (await Save(http, "family", new
        {
            family = new[] { new { relation = "spouse", full_name = "Кандидатенко Марія", birth_date = "1992-02-02", tax_id = TaxId } },
            verification_consent = true
        })).EnsureSuccessStatusCode();
        await Upload(http, "id_card");
        await Upload(http, "tax_id");
        (await http.PostAsync($"{Pub}/submit", null)).StatusCode.ShouldBe(expected);
    }

    [Fact]
    public async Task Personal_sheet_projection_has_marital_status_and_benefits_but_never_family_for_hr_admin()
    {
        var f = await Start();
        var http = await Login(f);
        await FillAndSubmitExpecting(http, f, HttpStatusCode.BadRequest);
        (await Save(http, "consent", Consent(3, true, Benefits))).EnsureSuccessStatusCode();
        // Чернетка: листка ще немає, пільги з неї кадровик через листок не бачить.
        var draft = await f.S.Hr.Get($"{Api}/questionnaires/{f.Questionnaire}/personal-sheet");
        draft.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await draft.Content.ReadAsStringAsync()).ShouldNotContain(Benefits);
        // Q-319: до надсилання кадровик бачить лише статус, СБ — нічого, документи не читаються.
        var draftCard = await f.S.Hr.Read<JsonNode>(await f.S.Hr.Get($"{Api}/questionnaires/{f.Questionnaire}"));
        draftCard["status"]!["status"]!.GetValue<string>().ShouldBe("opened");
        draftCard["data"]!.AsObject().Count.ShouldBe(0);
        draftCard["documents"]!.AsArray().Count.ShouldBe(0);
        var security = fx.ClientFor(await fx.CreateUser("security", ScopeKind.All, null));
        (await security.Get($"{Api}/questionnaires/{f.Questionnaire}/security")).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var file = await fx.Sql<Guid>($"select file_id as \"Value\" from portal.questionnaire_document where questionnaire_id = '{f.Questionnaire}' limit 1");
        (await f.S.Hr.Get($"/api/v1/files/{file}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await http.PostAsync($"{Pub}/submit", null)).EnsureSuccessStatusCode();

        var response = await f.S.Hr.Get($"{Api}/questionnaires/{f.Questionnaire}/personal-sheet");
        response.Headers.CacheControl!.NoStore.ShouldBeTrue();
        (await f.S.Hr.Get($"/api/v1/files/{file}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        var sheet = await f.S.Hr.Read<JsonNode>(response);
        sheet["templateVersion"]!.GetValue<int>().ShouldBe(3);
        sheet["data"]!["personal"]!["marital_status"]!.GetValue<string>().ShouldBe("single");
        sheet["data"]!["personal"]!["tax_id"]!.GetValue<string>().ShouldBe(TaxId);
        sheet["data"]!["consent"]!["has_benefits"]!.GetValue<bool>().ShouldBeTrue();
        sheet["data"]!["consent"]!["benefits"]!.GetValue<string>().ShouldBe(Benefits);
        sheet["data"]!["consent"]!["ack_personal_data"]!.GetValue<bool>().ShouldBeTrue();
        sheet["data"]!["family"].ShouldBeNull();
        sheet["data"]!["personal"]!.AsObject().ContainsKey("criminal_record").ShouldBeFalse();
        sheet["consent"]!["noticeVersion"]!.GetValue<string>().ShouldNotBeNullOrEmpty();
        sheet.ToJsonString().ShouldNotContain("Кандидатенко Марія");
        sheet.ToJsonString().ShouldNotContain("1992-02-02");

        // Деталь анкети для hr_admin: склад родини недоступний; пільги — за TDD (кадровик).
        var hr = await f.S.Hr.Read<JsonNode>(await f.S.Hr.Get($"{Api}/questionnaires/{f.Questionnaire}"));
        hr["data"]!["family"].ShouldBeNull();
        hr.ToJsonString().ShouldNotContain("Кандидатенко Марія");

        // Пакет 1С: пільги й дати ознайомлень, без складу родини.
        (await f.S.Hr.Post($"{Api}/questionnaires/{f.Questionnaire}/verify")).EnsureSuccessStatusCode();
        var json = JsonNode.Parse(await (await f.S.Hr.Get($"{Api}/questionnaires/{f.Questionnaire}/export?format=json")).Content.ReadAsStringAsync())!;
        json["person"]!["hasBenefits"]!.GetValue<string>().ShouldBe("Так");
        json["person"]!["benefits"]!.GetValue<string>().ShouldBe(Benefits);
        json["person"]!["ackPersonalDataOn"]!.GetValue<string>().ShouldMatch(@"^\d{4}-\d{2}-\d{2}$");
        json["person"]!["ackInternalRulesOn"]!.GetValue<string>().ShouldMatch(@"^\d{4}-\d{2}-\d{2}$");
        json.ToJsonString().ShouldNotContain("Кандидатенко Марія");

        // Аудит доступу без значень полів.
        var log = await fx.Sql<string>($"select coalesce(string_agg(t::text, ''), '') as \"Value\" from audit.access_log t where entity_id = '{f.Questionnaire}'");
        log.ShouldNotContain("учасник бойових дій");
    }

    [Fact]
    public async Task Personal_sheet_is_hidden_from_users_without_read_and_works_for_v1()
    {
        var f = await Start();
        (await f.S.RecruiterEast.Get($"{Api}/questionnaires/{f.Questionnaire}/personal-sheet")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await f.S.Hr.Get($"{Api}/questionnaires/{Guid.NewGuid()}/personal-sheet")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        await fx.Exec($"update portal.questionnaire set template_version = 1 where id = '{f.Questionnaire}'");
        await FillAndSubmit(await Login(f), f, version: 1);
        var sheet = await f.S.Hr.Read<JsonNode>(await f.S.Hr.Get($"{Api}/questionnaires/{f.Questionnaire}/personal-sheet"));
        sheet["templateVersion"]!.GetValue<int>().ShouldBe(1);
        sheet["data"]!["personal"]!["marital_status"]!.GetValue<string>().ShouldBe("single");
        sheet["data"]!["family"].ShouldBeNull();
        sheet["consent"]!["noticeVersion"].ShouldBeNull();
    }
}
