using System.Net;
using System.Text.Json.Nodes;
using Hrm.Modules.Development.Contracts;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>
/// Розвиток персоналу, зріз 3 (ТЗ 8), PR 1: види обов'язкового навчання — ознака, періодичність, тривалість, правило охоплення; дозволи ролей
/// і тогл development.events; гранти Access-міграції. Дані вигадані, курси й оргдані — власні для тесту.
/// </summary>
[Collection("hrm")]
public class DevelopmentTrainingTypeTests(HrmFixture fixture) : DevelopmentHarness(fixture)
{
    private const string Types = Api + "/training-types";

    private async Task WithEvents(bool enabled, Func<Task> action)
    {
        var was = await fx.Sql<bool>("select enabled from settings.feature_toggle where key = 'development.events'");
        await fx.Exec($"update settings.feature_toggle set enabled = {enabled} where key = 'development.events'");
        try { await action(); }
        finally { await fx.Exec($"update settings.feature_toggle set enabled = {was} where key = 'development.events'"); }
    }

    [Fact]
    public async Task Learning_admin_marks_a_course_mandatory_with_periodicity_and_coverage()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var course = await NewCourse(w.Admin, "Вигадана охорона праці " + Guid.NewGuid().ToString("N")[..6]);

            var before = await w.Admin.GetJson($"{Api}/courses/{course}/mandatory");
            before["isMandatory"]!.GetValue<bool>().ShouldBeFalse();

            var put = await w.Admin.Put($"{Api}/courses/{course}/mandatory", new
            {
                isMandatory = true, periodicityMonths = 12, defaultDurationHours = 8m, positionIds = new[] { w.Pos.Id }, categories = new[] { "Робітники" },
                functions = Array.Empty<string>(), enterpriseIds = new[] { w.Org.EnterpriseId }, version = before["version"]!.GetValue<uint>()
            });
            put.StatusCode.ShouldBe(HttpStatusCode.OK, await put.Content.ReadAsStringAsync());
            var saved = await w.Admin.Read<JsonNode>(put);
            saved["isMandatory"]!.GetValue<bool>().ShouldBeTrue();
            saved["periodicityMonths"]!.GetValue<int>().ShouldBe(12);
            saved["positionIds"]!.AsArray().Select(x => x!.GetValue<Guid>()).ShouldBe([w.Pos.Id]);

            var list = await w.Admin.GetJson($"{Types}?mandatory=mandatory&periodicity=periodic&q={Uri.EscapeDataString(saved["title"]!.GetValue<string>())}");
            list["items"]!.AsArray().Select(x => x!["courseId"]!.GetValue<Guid>()).ShouldContain(course);
            (await w.Admin.GetJson($"{Types}?periodicity=once&q={Uri.EscapeDataString(saved["title"]!.GetValue<string>())}"))["items"]!.AsArray().ShouldBeEmpty();

            var options = await w.Admin.GetJson($"{Types}/options");
            options["positions"]!.AsArray().Select(x => x!["value"]!.GetValue<string>()).ShouldContain(w.Pos.Id.ToString());
            options["enterprises"]!.AsArray().Select(x => x!["value"]!.GetValue<string>()).ShouldContain(w.Org.EnterpriseId.ToString());

            // Стара версія — 409; одноразово (без періодичності) — дозволено.
            var stale = await w.Admin.Put($"{Api}/courses/{course}/mandatory", new { isMandatory = true, version = before["version"]!.GetValue<uint>() });
            stale.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            var once = await w.Admin.Put($"{Api}/courses/{course}/mandatory", new { isMandatory = true, periodicityMonths = (int?)null });
            once.StatusCode.ShouldBe(HttpStatusCode.OK);
            (await w.Admin.Read<JsonNode>(once))["periodicityMonths"].ShouldBeNull();
        });
    }

    [Theory]
    [InlineData(0, null, "periodicity_invalid")]
    [InlineData(121, null, "periodicity_invalid")]
    [InlineData(12, 0, "duration_invalid")]
    public async Task Invalid_values_are_rejected(int periodicity, int? hours, string code)
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var course = await NewCourse(w.Admin);
            var r = await w.Admin.Put($"{Api}/courses/{course}/mandatory", new { isMandatory = true, periodicityMonths = periodicity, defaultDurationHours = (decimal?)hours });
            r.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await r.Content.ReadAsStringAsync()).ShouldContain(code);
        });
    }

    [Fact]
    public async Task Unknown_coverage_ids_and_missing_course_are_rejected()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var course = await NewCourse(w.Admin);
            var r = await w.Admin.Put($"{Api}/courses/{course}/mandatory", new { isMandatory = true, positionIds = new[] { Guid.NewGuid() } });
            r.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await r.Content.ReadAsStringAsync()).ShouldContain("coverage_invalid");
            (await w.Admin.Get($"{Api}/courses/{Guid.NewGuid()}/mandatory")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        });
    }

    [Theory]
    [InlineData("hiring_manager")]
    [InlineData("hrbp")]
    [InlineData("hr_admin")]
    [InlineData("employee")]
    public async Task Roles_without_catalog_manage_get_403(string role)
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var course = await NewCourse(w.Admin);
            var client = fx.ClientFor(await fx.CreateUser(role, ScopeKind.All, null));
            (await client.Get(Types)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await client.Get($"{Types}/options")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await client.Get($"{Api}/courses/{course}/mandatory")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await client.Put($"{Api}/courses/{course}/mandatory", new { isMandatory = true })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        });
    }

    [Fact]
    public async Task Endpoints_answer_404_while_the_toggle_is_off()
    {
        await using var w = await NewWorld();
        var course = await NewCourse(w.Admin);
        await WithEvents(false, async () =>
        {
            (await w.Admin.Get(Types)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await w.Admin.Put($"{Api}/courses/{course}/mandatory", new { isMandatory = true })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        });
    }

    [Fact]
    public async Task Access_migration_grants_event_permissions_to_existing_roles()
    {
        async Task<List<string>> Granted(string code) =>
            (await fx.Sql<string>($"select coalesce(string_agg(r.code, ',' order by r.code), '') from access.role_permission rp join access.role r on r.id = rp.role_id where rp.permission_code = '{code}'"))
            .Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();

        (await Granted(DevelopmentPermissionCodes.EventsRead)).ShouldBe(["hiring_manager", "hr_admin", "hrbp", "learning_admin"], ignoreOrder: true);
        (await Granted(DevelopmentPermissionCodes.EventsManage)).ShouldBe(["learning_admin"]);
        (await Granted(DevelopmentPermissionCodes.EventsFact)).ShouldBe(["hiring_manager", "learning_admin"], ignoreOrder: true);
        (await Granted(DevelopmentPermissionCodes.EventsReport)).ShouldBe(["hr_admin", "hrbp", "learning_admin"], ignoreOrder: true);
        (await Granted(DevelopmentPermissionCodes.BriefingRecord)).ShouldBe(["hiring_manager"]);
        (await fx.Sql<int>("select count(*)::int from settings.feature_toggle where key = 'development.events'")).ShouldBe(1);
    }
}
