using System.Net;
using System.Text.Json.Nodes;

namespace Hrm.IntegrationTests;

[Collection("hrm")]
public class CandidateViewTests(HrmFixture fx)
{
    private const string Views = SearchApi.Api + "/candidate-views";

    private static async Task<JsonNode> CreateView(ApiClient client, string name, object? filter = null, bool? isDefault = null)
    {
        var response = await client.Post(Views, new { name, filter, isDefault });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return await client.Read<JsonNode>(response);
    }

    private static async Task<string?> Code(HttpResponseMessage response) => await response.Code();

    [Fact]
    public async Task List_starts_with_six_system_views_with_fixed_ids_and_all_is_the_default()
    {
        var s = await Slice1Scenario.Create(fx);
        var list = (await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Get(Views))).AsArray();

        list.Take(6).Select(v => v!["isSystem"]!.GetValue<bool>()).ShouldAllBe(x => x);
        foreach (var code in new[] { "all", "mine", "overdue", "new_week", "no_application", "reserve" })
        {
            var expected = await fx.Sql<Guid>($"select md5('recruit.saved_view:system:{code}')::uuid as \"Value\"");
            list.Select(v => v!["id"]!.GetValue<Guid>()).ShouldContain(expected, code);
        }
        list[0]!["isDefault"]!.GetValue<bool>().ShouldBeTrue();
        list[0]!["count"].ShouldBeNull();
    }

    [Fact]
    public async Task Crud_copy_default_and_system_views_are_read_only()
    {
        var s = await Slice1Scenario.Create(fx);
        var c = s.RecruiterEast;
        var view = await CreateView(c, $"Київ {s.Tag}", new { cities = new[] { "Київ" } }, isDefault: true);
        var id = view["id"]!.GetValue<Guid>();
        view["isSystem"]!.GetValue<bool>().ShouldBeFalse();
        view["isDefault"]!.GetValue<bool>().ShouldBeTrue();

        var list = (await c.Read<JsonNode>(await c.Get(Views))).AsArray();
        list[0]!["isDefault"]!.GetValue<bool>().ShouldBeFalse("власний за замовчуванням витісняє системний");

        // Назва унікальна без урахування регістру.
        var dup = await c.Post(Views, new { name = $"київ {s.Tag}" });
        dup.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Code(dup)).ShouldBe("view_name_exists");

        // Зміна з версією; застаріла версія — 409 concurrency.
        var version = view["version"]!.GetValue<uint>();
        var updated = await c.Read<JsonNode>(await c.Put($"{Views}/{id}", new { name = $"Київ2 {s.Tag}", version, isDefault = true }));
        updated["name"]!.GetValue<string>().ShouldBe($"Київ2 {s.Tag}");
        var stale = await c.Put($"{Views}/{id}", new { name = $"Київ3 {s.Tag}", version });
        stale.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Code(stale)).ShouldBe("concurrency");

        // Системні: змінити й видалити не можна, скопіювати можна.
        var systemId = await fx.Sql<Guid>("select md5('recruit.saved_view:system:mine')::uuid as \"Value\"");
        var put = await c.Put($"{Views}/{systemId}", new { name = "Х" });
        put.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Code(put)).ShouldBe("view_read_only");
        var del = await c.Delete($"{Views}/{systemId}");
        del.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var copy = await c.Read<JsonNode>(await c.Post($"{Views}/{systemId}/copy"));
        copy["isSystem"]!.GetValue<bool>().ShouldBeFalse();
        copy["name"]!.GetValue<string>().ShouldBe("Мої (копія)");
        copy["isDefault"]!.GetValue<bool>().ShouldBeFalse();
        var copy2 = await c.Read<JsonNode>(await c.Post($"{Views}/{systemId}/copy"));
        copy2["name"]!.GetValue<string>().ShouldBe("Мої (копія) 2");

        (await c.Delete($"{Views}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await c.Delete($"{Views}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Foreign_view_is_404_identical_to_a_missing_one()
    {
        var s = await Slice1Scenario.Create(fx);
        var view = await CreateView(s.RecruiterEast, $"Мій {s.Tag}");
        var id = view["id"]!.GetValue<Guid>();

        var foreign = await s.RecruiterWest.Put($"{Views}/{id}", new { name = "Чужий" });
        var missing = await s.RecruiterWest.Put($"{Views}/{Guid.NewGuid()}", new { name = "Чужий" });
        foreign.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        missing.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Code(foreign)).ShouldBe(await Code(missing));
        (await s.RecruiterWest.Delete($"{Views}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await s.RecruiterWest.Post($"{Views}/{id}/copy")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        // Чужий вид не видно в списку.
        var list = (await s.RecruiterWest.Read<JsonNode>(await s.RecruiterWest.Get(Views))).AsArray();
        list.Select(v => v!["id"]!.GetValue<Guid>()).ShouldNotContain(id);
    }

    [Fact]
    public async Task Personal_views_are_limited_to_the_setting_with_422()
    {
        var s = await Slice1Scenario.Create(fx);
        for (var i = 0; i < 30; i++) await CreateView(s.RecruiterEast, $"В{i} {s.Tag}");
        var over = await s.RecruiterEast.Post(Views, new { name = $"Зайвий {s.Tag}" });
        over.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await Code(over)).ShouldBe("views_limit");
    }

    [Fact]
    public async Task Invalid_view_is_400_and_search_text_is_never_stored()
    {
        var s = await Slice1Scenario.Create(fx);
        (await s.RecruiterEast.Post(Views, new { name = "" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await s.RecruiterEast.Post(Views, new { name = $"К {s.Tag}", columns = new[] { "nonsense" } })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await s.RecruiterEast.Post(Views, new { name = $"К {s.Tag}", filter = new { stages = new[] { "no_such_stage" } } }))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // Додаткове поле q у тілі не потрапляє в збережений JSON.
        var response = await s.RecruiterEast.Post(Views, new { name = $"Без q {s.Tag}", q = "СекретнеІм'я", filter = new { q = "СекретнеІм'я" } });
        response.IsSuccessStatusCode.ShouldBeTrue();
        (await fx.Sql<int>("select count(*)::int as \"Value\" from recruit.saved_view where filter::text ilike '%Секретне%' or sort::text ilike '%Секретне%' or columns::text ilike '%Секретне%'"))
            .ShouldBe(0);
    }

    [Fact]
    public async Task View_counts_equal_the_total_of_the_same_search()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var id = await s.NewCandidate(s.RecruiterEast, $"Лічильник{s.Tag}");
        await s.Apply(s.RecruiterEast, vacancy, id);
        await s.NewCandidate(s.RecruiterEast, $"БезНайму{s.Tag}");

        var list = (await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Get($"{Views}?counts=true"))).AsArray();
        list.Count.ShouldBeGreaterThanOrEqualTo(5);
        foreach (var view in list.Take(6))
        {
            view!["countTimedOut"]!.GetValue<bool>().ShouldBeFalse();
            var count = view["count"]!.GetValue<int>();
            var total = (await s.RecruiterEast.Search(new { filter = view["filter"], include = new[] { "total" }, limit = 1 }))["total"]!.GetValue<int>();
            count.ShouldBe(total, view["name"]!.GetValue<string>());
        }
    }
}
