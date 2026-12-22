using System.Net;
using System.Text.Json.Nodes;
using ClosedXML.Excel;
using Hrm.Modules.Org.Domain;
using Hrm.Modules.Reports.Contracts;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>Понаднормові з табеля (Q-325): завантаження «все або нічого», області, тогл, HR-метрика з порогом і ознака вигорання. Дані вигадані.</summary>
[Collection("hrm")]
public class OvertimeTests(HrmFixture fx)
{
    private const string Import = "/api/v1/org/overtime/import";
    private const string Metric = "/api/v1/reports/hr-metrics/values?metric=overtime";
    private static string Month => CabinetExtensions.Today().ToString("yyyy-MM");

    private static byte[] File(params (string ExtRef, string Month, string Hours)[] rows)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("overtime");
        string[] head = ["employee_ext_ref", "month", "hours"];
        for (var i = 0; i < 3; i++) ws.Cell(1, i + 1).Value = head[i];
        for (var i = 0; i < rows.Length; i++) (ws.Cell(i + 2, 1).Value, ws.Cell(i + 2, 2).Value, ws.Cell(i + 2, 3).Value) = (rows[i].ExtRef, rows[i].Month, rows[i].Hours);
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private sealed record Scn(OrgData Org, Department Root, Department Big, Department Small, List<Employment> InBig, List<Employment> InSmall);

    private async Task<Scn> Build()
    {
        var org = await OrgData.Create(fx, fileSource: true);
        var root = await org.Dept("Кластер Табель");
        var big = await org.Dept("Великий Табель", root);
        var small = await org.Dept("Малий Табель", root);
        var position = await org.Position("Оператор Табель");
        async Task<List<Employment>> Staff(Department d, int n)
        {
            var unit = await org.Unit(d, position, n);
            var list = new List<Employment>();
            for (var i = 0; i < n; i++) list.Add(await org.Employ(await org.Person($"Табельна{i}", "Тест"), unit, CabinetExtensions.Today().AddDays(-400)));
            return list;
        }
        return new Scn(org, root, big, small, await Staff(big, 10), await Staff(small, 3));
    }

    private async Task Snapshot()
    {
        for (var i = 0; i < 120; i++)
        {
            await using var scope = fx.Factory.Services.CreateAsyncScope();
            if (await scope.ServiceProvider.GetRequiredService<IReportsJobs>().RunSnapshot(CancellationToken.None) >= 0) return;
            await Task.Delay(500);
        }
        throw new TimeoutException("Замок побудови знімків не звільнився");
    }

    [Fact]
    public async Task File_with_an_error_changes_nothing_and_foreign_people_look_unknown()
    {
        var s = await Build();
        await using var _ = s.Org;
        var url = $"{Import}?source={s.Org.Source}";
        var admin = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.Subtree, s.Big.Id));
        var mine = (s.InBig[0].ExtRef, Month, "12,5");
        Task<int> Stored() => fx.Sql<int>($"select count(*)::int as \"Value\" from org.overtime_month where source = '{s.Org.Source}'");

        var bad = await admin.Read<JsonNode>(await admin.PostFile(url, File(mine, mine, (s.InSmall[0].ExtRef, Month, "3"), (s.InBig[1].ExtRef, Month, "-1"), (s.InBig[1].ExtRef, "2020-01", "1")), "t.xlsx"));
        bad["applied"]!.GetValue<bool>().ShouldBeFalse();
        bad["errors"]!.AsArray().Select(e => (e!["row"]!.GetValue<int>(), e["code"]!.GetValue<string>()))
            .ShouldBe([(3, "duplicate"), (4, "person_not_found"), (5, "bad_hours"), (6, "not_employed")]);
        (await Stored()).ShouldBe(0);
        (await admin.Read<JsonNode>(await admin.PostFile(url + "&dryRun=true", File(mine), "t.xlsx")))["applied"]!.GetValue<bool>().ShouldBeFalse();
        (await Stored()).ShouldBe(0);

        var ok = await admin.Read<JsonNode>(await admin.PostFile(url, File(mine), "t.xlsx"));
        (ok["applied"]!.GetValue<bool>(), ok["periods"]![0]!.GetValue<string>()).ShouldBe((true, Month));
        (await Stored()).ShouldBe(1);
        // Повтор замінює, а не додає.
        (await admin.Read<JsonNode>(await admin.PostFile(url, File((mine.ExtRef, Month, "7")), "t.xlsx")))["existing"]!.GetValue<int>().ShouldBe(1);
        (await fx.Sql<decimal>($"select hours as \"Value\" from org.overtime_month where source = '{s.Org.Source}'")).ShouldBe(7m);

        var history = await (await admin.Get("/api/v1/org/overtime/imports")).Content.ReadAsStringAsync();
        JsonNode.Parse(history)!.AsArray().Count.ShouldBe(4);
        history.ShouldNotContain("12.5");
        (await admin.Get("/api/v1/org/overtime/template")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Import_needs_permission_and_the_toggle()
    {
        var manager = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.All, null));
        (await manager.PostFile(Import, File(("x", Month, "1")), "t.xlsx")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await manager.Get("/api/v1/org/overtime/imports")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var admin = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var hrbp = fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.All, null));
        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'org.overtime'");
        try
        {
            (await admin.PostFile(Import, File(("x", Month, "1")), "t.xlsx")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await hrbp.Get(Metric)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await hrbp.GetJson("/api/v1/reports/hr-metrics/summary"))["overtime"].ShouldBeNull();
        }
        finally { await fx.Exec("update settings.feature_toggle set enabled = true where key = 'org.overtime'"); }
        (await manager.Get(Metric)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Metric_and_burnout_signal_show_groups_only()
    {
        var s = await Build();
        await using var _ = s.Org;
        var admin = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        // У великому: п'ятеро по 30 год, решта — нуль. У малому троє по 30 год.
        var rows = s.InBig.Select((e, i) => (e.ExtRef, Month, i < 5 ? "30" : "0")).Concat(s.InSmall.Select(e => (e.ExtRef, Month, "30"))).ToArray();
        (await admin.Read<JsonNode>(await admin.PostFile($"{Import}?source={s.Org.Source}", File(rows), "t.xlsx")))["applied"]!.GetValue<bool>().ShouldBeTrue();
        await Snapshot();

        var hrbp = fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.Subtree, s.Big.Id));
        var total = (await hrbp.GetJson(Metric))["total"]!["values"]!;
        (total["sum"]!["value"]!.GetValue<decimal>(), total["avg"]!["value"]!.GetValue<decimal>()).ShouldBe((150m, 15m));
        var small = fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.Subtree, s.Small.Id));
        var hidden = (await small.GetJson(Metric))["total"]!["values"]!;
        foreach (var c in new[] { "sum", "avg" }) (hidden[c]!["suppressed"]!.GetValue<bool>(), hidden[c]!["value"]).ShouldBe((true, null));
        (await hrbp.Get($"{Metric}&departmentId={s.Small.Id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var manager = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, s.Root.Id));
        var raw = await (await manager.Get("/api/v1/manager/risks")).Content.ReadAsStringAsync();
        var risks = JsonNode.Parse(raw)!;
        JsonNode Signal(Department d) => risks["departments"]!.AsArray().Single(x => x!["departmentId"]!.GetValue<Guid>() == d.Id)!["risks"]!.AsArray()
            .Single(x => x!["kind"]!.GetValue<string>() == "burnout")!["signals"]!.AsArray().Single(x => x!["code"]!.GetValue<string>() == "overtime")!;
        var signal = Signal(s.Big);
        (signal["state"]!.GetValue<string>(), signal["value"]!.GetValue<decimal>(), signal["count"]!.GetValue<decimal>()).ShouldBe(("fired", 50m, 5m));
        Signal(s.Small)["state"]!.GetValue<string>().ShouldBe("hidden");
        Signal(s.Small)["count"].ShouldBeNull();
        risks["notes"]!.AsArray().Select(n => n!["code"]!.GetValue<string>()).ShouldNotContain("overtime_missing");
        raw.ShouldNotContain("Табельна");
    }
}
