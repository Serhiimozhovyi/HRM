using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hrm.Modules.CandidatePortal.Contracts;
using Hrm.Platform.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.IntegrationTests;

/// <summary>
/// Відомості про судимість (рішення Сергія, 2026-12-14, Q-285): кадровик бачить лише «так/ні», зміст — лише служба безпеки;
/// у БД зміст зашифровано; кадровик не бачить і не перезаписує зміст; у пакет для 1С не йде.
/// </summary>
public sealed partial class PortalTests
{
    private const string CriminalDetails = "Вигадана тестова судимість ст. 999";

    private static JsonObject WithCriminalRecord(object personal, string details)
    {
        var node = JsonSerializer.SerializeToNode(personal)!.AsObject();
        node["criminal_record"] = "yes";
        node["criminal_details"] = details;
        return node;
    }

    [Fact]
    public async Task Criminal_details_are_encrypted_and_visible_only_to_security_hr_sees_yes_no()
    {
        var f = await Start();
        await FillAndSubmit(await Login(f), f, criminalDetails: CriminalDetails);

        // У БД — шифротекст.
        var raw = await fx.Sql<string>($"select data::text as \"Value\" from portal.questionnaire where id = '{f.Questionnaire}'");
        raw.ShouldNotContain(CriminalDetails);
        raw.ShouldNotContain("ст. 999");

        // Кадровик (hr_admin): лише «так/ні».
        var hr = await f.S.Hr.Read<JsonNode>(await f.S.Hr.Get($"{Api}/questionnaires/{f.Questionnaire}"));
        hr["data"]!["personal"]!["criminal_record"]!.GetValue<string>().ShouldBe("yes");
        hr["data"]!["personal"]!.AsObject().ContainsKey("criminal_details").ShouldBeFalse();
        hr.ToJsonString().ShouldNotContain("ст. 999");
        var list = await f.S.Hr.Get($"{Api}/questionnaires");
        (await list.Content.ReadAsStringAsync()).ShouldNotContain("ст. 999");

        // Виправлення кадровиком: надісланий зміст ігнорується, збережений лишається.
        var edit = WithCriminalRecord(Personal(f.Email), "Перезаписано кадровиком");
        var corrected = await f.S.Hr.Put($"{Api}/questionnaires/{f.Questionnaire}/sections/personal", new { data = edit });
        corrected.StatusCode.ShouldBe(HttpStatusCode.OK, await corrected.Content.ReadAsStringAsync());
        var correctedText = await corrected.Content.ReadAsStringAsync();
        correctedText.ShouldNotContain("ст. 999");
        correctedText.ShouldNotContain("Перезаписано кадровиком");
        // Без поля взагалі (форма кадровика його не має): «так» без змісту не відхиляється, зміст не стирається.
        var withoutDetails = JsonSerializer.SerializeToNode(Personal(f.Email))!.AsObject();
        withoutDetails["criminal_record"] = "yes";
        (await f.S.Hr.Put($"{Api}/questionnaires/{f.Questionnaire}/sections/personal", new { data = withoutDetails })).EnsureSuccessStatusCode();

        // «Так/ні» кадровик без дозволу СБ теж не змінює: збережене «так» лишається.
        var flip = JsonSerializer.SerializeToNode(Personal(f.Email))!.AsObject(); // criminal_record = "no"
        var flipped = await f.S.Hr.Read<JsonNode>(await f.S.Hr.Put($"{Api}/questionnaires/{f.Questionnaire}/sections/personal", new { data = flip }));
        flipped["data"]!["personal"]!["criminal_record"]!.GetValue<string>().ShouldBe("yes");
        flipped["corrections"]!.AsArray().Select(c => c!["path"]!.GetValue<string>()).ShouldNotContain("personal.criminal_record");

        // Служба безпеки бачить зміст (незмінений).
        var security = fx.ClientFor(await fx.CreateUser("security", ScopeKind.All, null));
        var section = await security.Read<JsonNode>(await security.Get($"{Api}/questionnaires/{f.Questionnaire}/security"));
        section["securityFields"]!["personal"]!["criminal_details"]!.GetValue<string>().ShouldBe(CriminalDetails);
        section["securityFields"]!["personal"]!["criminal_record"]!.GetValue<string>().ShouldBe("yes");
        // Кадровик з дозволом СБ бачить зміст і в повній анкеті.
        var hrSecurityUser = await fx.CreateUser("hr_admin", ScopeKind.All, null);
        await fx.Grant(hrSecurityUser, "security", ScopeKind.All, null);
        var hrSecurity = fx.ClientFor(hrSecurityUser);
        var full = await hrSecurity.Read<JsonNode>(await hrSecurity.Get($"{Api}/questionnaires/{f.Questionnaire}"));
        full["data"]!["personal"]!["criminal_details"]!.GetValue<string>().ShouldBe(CriminalDetails);

        // Рекрутер і керівник — як і раніше, змісту анкети не бачать.
        (await f.S.RecruiterEast.Get($"{Api}/questionnaires/{f.Questionnaire}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await f.S.RecruiterEast.Get($"{Api}/questionnaires/{f.Questionnaire}/security")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await f.S.Manager.Get($"{Api}/questionnaires/{f.Questionnaire}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await f.S.Manager.Get($"{Api}/questionnaires/{f.Questionnaire}/security")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // Пакет для 1С: без змісту, навіть коли експортує той, хто має дозвіл СБ.
        (await f.S.Hr.Post($"{Api}/questionnaires/{f.Questionnaire}/verify")).EnsureSuccessStatusCode();
        foreach (var client in new[] { f.S.Hr, hrSecurity })
        {
            var json = await client.Get($"{Api}/questionnaires/{f.Questionnaire}/export?format=json");
            json.StatusCode.ShouldBe(HttpStatusCode.OK);
            (await json.Content.ReadAsStringAsync()).ShouldNotContain("ст. 999");
            var xlsx = await client.Get($"{Api}/questionnaires/{f.Questionnaire}/export?format=xlsx");
            using var book = new ClosedXML.Excel.XLWorkbook(new MemoryStream(await xlsx.Content.ReadAsByteArrayAsync()));
            book.Worksheets.SelectMany(w => w.CellsUsed()).Select(c => c.GetString()).ShouldAllBe(v => !v.Contains("ст. 999"));
        }

        // Аудит, черга подій і журнали — без змісту.
        (await fx.Sql<string>($"select coalesce(string_agg(changes::text, ' '), '') as \"Value\" from audit.change_log where entity_id = '{f.Questionnaire}'"))
            .ShouldNotContain("ст. 999");
        (await fx.Sql<string>("select coalesce(string_agg(payload::text, ' '), '') as \"Value\" from platform.outbox_message")).ShouldNotContain("ст. 999");
        fx.Log.Text().ShouldNotContain("ст. 999");
    }

    [Fact]
    public async Task Plaintext_criminal_details_stored_before_the_decision_are_encrypted_by_the_job()
    {
        var f = await Start();
        await FillAndSubmit(await Login(f), f);
        // Імітація рядка, записаного до рішення: зміст відкритим текстом.
        await fx.Exec($"update portal.questionnaire set data = jsonb_set(jsonb_set(data, '{{personal,criminal_record}}', '\"yes\"'), '{{personal,criminal_details}}', '\"{CriminalDetails}\"') where id = '{f.Questionnaire}'");
        (await fx.Sql<string>($"select data::text as \"Value\" from portal.questionnaire where id = '{f.Questionnaire}'")).ShouldContain(CriminalDetails);

        await using (var scope = fx.Factory.Services.CreateAsyncScope())
            (await scope.ServiceProvider.GetRequiredService<IPortalJobs>().ProtectPlaintextFields()).ShouldBeGreaterThanOrEqualTo(1);
        (await fx.Sql<string>($"select data::text as \"Value\" from portal.questionnaire where id = '{f.Questionnaire}'")).ShouldNotContain("ст. 999");
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IPortalJobs>().ProtectPlaintextFields(); // повторно — нічого не ламає

        var security = fx.ClientFor(await fx.CreateUser("security", ScopeKind.All, null));
        var section = await security.Read<JsonNode>(await security.Get($"{Api}/questionnaires/{f.Questionnaire}/security"));
        section["securityFields"]!["personal"]!["criminal_details"]!.GetValue<string>().ShouldBe(CriminalDetails);
    }

    [Fact]
    public async Task Candidate_resaving_the_draft_keeps_criminal_details_encrypted()
    {
        var f = await Start();
        var http = await Login(f);
        for (var i = 0; i < 2; i++)
        {
            (await Save(http, "personal", WithCriminalRecord(Personal(f.Email), CriminalDetails))).EnsureSuccessStatusCode();
            (await fx.Sql<string>($"select data::text as \"Value\" from portal.questionnaire where id = '{f.Questionnaire}'")).ShouldNotContain("ст. 999");
        }
        var own = await http.GetFromJsonAsync<JsonNode>(Pub);
        own!["data"]!["personal"]!["criminal_details"]!.GetValue<string>().ShouldBe(CriminalDetails);
    }
}
