using Hrm.Platform.Security;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace Hrm.IntegrationTests;

/// <summary>Бібліотека матеріалів (БВ-16): стани, видимість працівнику, файл і відсутність будь-якого сліду читання. Дані вигадані.</summary>
[Collection("hrm")]
public class PsychMaterialTests(HrmFixture fx)
{
    private readonly PsychHarness _psych = new(fx);
    private const string B = PsychHarness.Base + "/materials";
    private const string My = PsychHarness.Base + "/my/materials";
    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj<<>>endobj\ntrailer<<>>\n%%EOF");

    private static async Task<JsonNode> Ok(HttpResponseMessage response, HttpStatusCode code = HttpStatusCode.OK)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(code, body);
        return JsonNode.Parse(body)!;
    }

    private static async Task Code(HttpResponseMessage response, HttpStatusCode status, string? code = null)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(status, body);
        if (code is not null) body.ShouldContain(code);
    }

    private async Task<object> Body(string title, string? body = null, string? link = null, uint? version = null)
    {
        var topic = await fx.Sql<string>("select code as \"Value\" from psych.topic where active order by sort limit 1");
        return new { kind = "exercise", topicCode = topic, title, summary = "Короткий опис", body, link, version };
    }

    private static async Task<JsonNode?> Find(ApiClient client, string url, Guid id) =>
        (await Ok(await client.Get(url))).AsArray().FirstOrDefault(x => x!["id"]!.GetValue<Guid>() == id);

    [Fact]
    public async Task Material_goes_from_draft_to_published_to_archive_and_back()
    {
        var p = await _psych.NewPsychologist();
        var (_, e) = await _psych.NewEmployee();
        var created = await Ok(await p.Client.Post(B, await Body("Дихальна вправа")), HttpStatusCode.Created);
        var id = created["id"]!.GetValue<Guid>();
        await Code(await p.Client.Post($"{B}/{id}/publish"), HttpStatusCode.UnprocessableEntity, "material_empty");
        await Code(await p.Client.Put($"{B}/{id}", await Body("X", link: "http://example.test/", version: created["version"]!.GetValue<uint>())), HttpStatusCode.UnprocessableEntity);
        await Code(await p.Client.Put($"{B}/{id}", await Body("X", link: "javascript:alert(1)", version: created["version"]!.GetValue<uint>())), HttpStatusCode.UnprocessableEntity);

        var saved = await Ok(await p.Client.Put($"{B}/{id}", await Body("Дихальна вправа", "Вдих і видих", version: created["version"]!.GetValue<uint>())));
        await Code(await p.Client.Put($"{B}/{id}", await Body("Застаріле", "x", version: created["version"]!.GetValue<uint>())), HttpStatusCode.Conflict);
        (await Find(e, My, id)).ShouldBeNull();

        // Редагує й публікує інший психолог служби.
        var other = await _psych.NewPsychologist();
        await Ok(await other.Client.Post($"{B}/{id}/publish"));
        (await Find(e, My, id))!["body"]!.GetValue<string>().ShouldBe("Вдих і видих");
        await Code(await p.Client.Post($"{B}/{id}/publish"), HttpStatusCode.Conflict, "invalid_status");
        saved["status"]!.GetValue<string>().ShouldBe("draft");

        await Ok(await p.Client.Post($"{B}/{id}/archive"));
        (await Find(e, My, id)).ShouldBeNull();
        await Code(await p.Client.PostUpload($"{B}/{id}/file", Pdf, "a.pdf"), HttpStatusCode.Conflict, "invalid_status");
        await Ok(await p.Client.Post($"{B}/{id}/publish"));
        (await Find(e, My, id)).ShouldNotBeNull();
    }

    [Fact]
    public async Task File_is_served_only_while_published_and_nobody_records_the_reader()
    {
        var p = await _psych.NewPsychologist();
        var (user, e) = await _psych.NewEmployee();
        var id = (await Ok(await p.Client.Post(B, await Body("Пам'ятка")), HttpStatusCode.Created))["id"]!.GetValue<Guid>();
        await Code(await p.Client.PostUpload($"{B}/{id}/file", Encoding.ASCII.GetBytes("MZ"), "a.exe"), HttpStatusCode.UnsupportedMediaType, "file_type_not_allowed");
        await Ok(await p.Client.PostUpload($"{B}/{id}/file", Pdf, "stara.pdf"));
        var first = await fx.Sql<Guid>($"select file_id as \"Value\" from psych.material where id = '{id}'");
        await Ok(await p.Client.PostUpload($"{B}/{id}/file", Pdf, "pamiatka.pdf"));
        var file = await fx.Sql<Guid>($"select file_id as \"Value\" from psych.material where id = '{id}'");
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from files.file where id = '{first}'")).ShouldBe(0, "замінений файл видалено");

        await Code(await e.Post($"{My}/file", new { materialId = id }), HttpStatusCode.NotFound);
        await Ok(await p.Client.Post($"{B}/{id}/publish"));

        const string traces = "select ((select count(*) from psych.access_log) + (select count(*) from psych.change_log) + (select count(*) from psych.outbox_message))::int as \"Value\"";
        var before = await fx.Sql<int>(traces);
        (await Find(e, My, id))!["fileName"]!.GetValue<string>().ShouldBe("pamiatka.pdf");
        var response = await e.Post($"{My}/file", new { materialId = id });
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsByteArrayAsync()).ShouldBe(Pdf);
        (await fx.Sql<int>(traces)).ShouldBe(before);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from audit.access_log where user_id = '{user.Id}' or entity_id = '{file}'")).ShouldBe(0);

        // Спільний ендпоінт файлів, який журналює завантаження, цих файлів не віддає нікому.
        await Code(await e.Get($"/api/v1/files/{file}"), HttpStatusCode.Forbidden);
        var recruiter = fx.ClientFor(await fx.CreateUser("recruiter", ScopeKind.All, null));
        await Code(await recruiter.Get($"/api/v1/files/{file}"), HttpStatusCode.NotFound, "file_not_found");

        // Опублікований матеріал не може стати порожнім.
        await Code(await p.Client.Delete($"{B}/{id}/file"), HttpStatusCode.UnprocessableEntity, "material_empty");
        await Ok(await p.Client.Post($"{B}/{id}/archive"));
        await Code(await e.Post($"{My}/file", new { materialId = id }), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Only_psychologists_manage_materials_and_the_toggle_hides_the_library()
    {
        var p = await _psych.NewPsychologist();
        var (_, e) = await _psych.NewEmployee();
        await Code(await e.Get(B), HttpStatusCode.Forbidden);
        await Code(await e.Post(B, await Body("Чуже", "x")), HttpStatusCode.Forbidden);
        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'psych.materials'");
        try
        {
            await Code(await e.Get(My), HttpStatusCode.NotFound);
            await Code(await p.Client.Get(B), HttpStatusCode.NotFound);
        }
        finally { await fx.Exec("update settings.feature_toggle set enabled = true where key = 'psych.materials'"); }
    }
}
