using System.Net;
using System.Text.Json.Nodes;
using ClosedXML.Excel;
using Hrm.Platform.Security;
using Shouldly;

namespace Hrm.IntegrationTests;

/// <summary>Кластер підприємства й категорія посади (Q-291): ручне значення HR, значення з 1С має перевагу, порожнє з 1С ручного не стирає.</summary>
[Collection("hrm")]
public class OrgDimensionsTests(HrmFixture fx)
{
    private const string Url = "/api/v1/org/dimensions";

    [Fact]
    public async Task Manual_values_survive_an_empty_import_and_give_way_to_a_value_from_1c()
    {
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var tag = $"dm{Guid.NewGuid():N}"[..10];
        var source = $"file:{tag}";
        await Import(hr, source, tag, cluster: null, category: null);
        var enterprise = await fx.Sql<Guid>($"select id from org.enterprise where source = '{source}'");
        var position = await fx.Sql<Guid>($"select id from org.position where source = '{source}'");

        await Expect(hr.Put($"{Url}/clusters", new { ids = new[] { enterprise }, value = " Північ " }), HttpStatusCode.NoContent);
        await Expect(hr.Put($"{Url}/categories", new { ids = new[] { position }, value = "Робітники" }), HttpStatusCode.NoContent);
        (await Row(hr, tag, "enterprises", enterprise))["cluster"]!.GetValue<string>().ShouldBe("Північ");

        // Порожнє з 1С — ручне лишається.
        await Import(hr, source, tag, cluster: "", category: "");
        (await Row(hr, tag, "enterprises", enterprise))["cluster"]!.GetValue<string>().ShouldBe("Північ");
        (await Row(hr, tag, "positions", position))["category"]!.GetValue<string>().ShouldBe("Робітники");

        // Значення з 1С перезаписує ручне й більше не редагується.
        await Import(hr, source, tag, cluster: "Центр", category: "Керівники");
        var row = await Row(hr, tag, "enterprises", enterprise);
        row["cluster"]!.GetValue<string>().ShouldBe("Центр");
        row["editable"]!.GetValue<bool>().ShouldBeFalse();
        (await Row(hr, tag, "positions", position))["category"]!.GetValue<string>().ShouldBe("Керівники");
        await Expect(hr.Put($"{Url}/clusters", new { ids = new[] { enterprise }, value = "Північ" }), HttpStatusCode.Conflict);
        await Expect(hr.Put($"{Url}/categories", new { ids = new[] { position }, value = (string?)null }), HttpStatusCode.Conflict);

        // 1С перестала передавати — значення зникає, поле знову веде HR.
        await Import(hr, source, tag, cluster: null, category: "");
        row = await Row(hr, tag, "enterprises", enterprise);
        row["cluster"].ShouldBeNull();
        row["editable"]!.GetValue<bool>().ShouldBeTrue();
    }

    /// <summary>Назва функції (Q-174): необов'язкова колонка; без неї лишається попередня, порожня клітинка повертає показ коду.</summary>
    [Fact]
    public async Task Function_name_comes_from_an_optional_column_of_the_import()
    {
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var tag = $"fn{Guid.NewGuid():N}"[..10];
        var source = $"file:{tag}";
        async Task<string?> Function()
        {
            var id = await fx.Sql<Guid>($"select id from org.position where source = '{source}'");
            return (await Row(hr, tag, "positions", id))["function"]?.GetValue<string>();
        }
        await Import(hr, source, tag, null, null, ("function", tag));
        (await Function()).ShouldBe(tag);
        await Import(hr, source, tag, null, null, ("function", tag), ("function_name", "Вигадана функція"));
        (await Function()).ShouldBe("Вигадана функція");
        await Import(hr, source, tag, null, null);
        (await Function()).ShouldBe("Вигадана функція");
        await Import(hr, source, tag, null, null, ("function_name", ""));
        (await Function()).ShouldBe(tag);
    }

    /// <summary>Грейд посади (Q-173): необов'язкова колонка, без неї значення лишається.</summary>
    [Fact]
    public async Task Position_grade_comes_from_an_optional_column_of_the_import()
    {
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var tag = $"gr{Guid.NewGuid():N}"[..10];
        var source = $"file:{tag}";
        await Import(hr, source, tag, null, null, ("grade", "G4"));
        await Import(hr, source, tag, null, null);
        var id = await fx.Sql<Guid>($"select id from org.position where source = '{source}'");
        (await Row(hr, tag, "positions", id))["grade"]!.GetValue<string>().ShouldBe("G4");
        await Import(hr, source, tag, null, null, ("grade", ""));
        (await Row(hr, tag, "positions", id))["grade"].ShouldBeNull();
    }

    [Fact]
    public async Task The_directory_needs_the_import_permission_and_valid_rows()
    {
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        await Expect(hr.Put($"{Url}/clusters", new { ids = new[] { Guid.NewGuid() }, value = "Північ" }), HttpStatusCode.NotFound);
        await Expect(hr.Put($"{Url}/categories", new { ids = Array.Empty<Guid>(), value = "Х" }), HttpStatusCode.UnprocessableEntity);
        var learning = fx.ClientFor(await fx.CreateUser("learning_admin", ScopeKind.All, null));
        await Expect(learning.Get(Url), HttpStatusCode.Forbidden);
        await Expect(learning.Put($"{Url}/clusters", new { ids = new[] { Guid.NewGuid() }, value = "Північ" }), HttpStatusCode.Forbidden);
    }

    private static async Task Expect(Task<HttpResponseMessage> call, HttpStatusCode code)
    {
        using var r = await call;
        r.StatusCode.ShouldBe(code, await r.Content.ReadAsStringAsync());
    }

    private static async Task<JsonObject> Row(ApiClient hr, string tag, string list, Guid id) =>
        (await hr.Read<JsonNode>(await hr.Get($"{Url}?q={tag}")))[list]!.AsArray().Single(x => x!["id"]!.GetValue<Guid>() == id)!.AsObject();

    /// <summary>Файл із однією посадою й підприємством; <paramref name="cluster"/> null — колонки cluster немає.</summary>
    private static async Task Import(ApiClient hr, string source, string tag, string? cluster, string? category, params (string Column, string Value)[] position)
    {
        var file = OrgWorkbook.Build([new($"{tag}-D", $"Відділ {tag}", Enterprise: $"ТОВ «{tag}»")], [new($"{tag}-P", $"Посада {tag}", category)],
            [new($"{tag}-U", $"{tag}-D", $"{tag}-P", "1", null)], []);
        if (position.Length > 0)
        {
            using var wb = new XLWorkbook(new MemoryStream(file));
            var sheet = wb.Worksheet("positions");
            foreach (var (name, value) in position)
            {
                var column = sheet.Row(1).LastCellUsed()!.Address.ColumnNumber + 1;
                sheet.Cell(1, column).Value = name;
                sheet.Cell(2, column).Value = value;
            }
            using var ms = new MemoryStream();
            wb.SaveAs(ms);
            file = ms.ToArray();
        }
        if (cluster is not null)
        {
            using var wb = new XLWorkbook(new MemoryStream(file));
            var sheet = wb.Worksheet("departments");
            var column = sheet.Row(1).LastCellUsed()!.Address.ColumnNumber + 1;
            sheet.Cell(1, column).Value = "cluster";
            sheet.Cell(2, column).Value = cluster;
            using var ms = new MemoryStream();
            wb.SaveAs(ms);
            file = ms.ToArray();
        }
        var report = await hr.Read<JsonNode>(await hr.PostFile($"/api/v1/org/import?source={source}", file, "org.xlsx"));
        report["errors"]!.AsArray().ShouldBeEmpty();
    }
}
