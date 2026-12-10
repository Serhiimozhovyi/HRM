using System.Net;
using System.Text.Json.Nodes;
using Hrm.Modules.Audit.Infrastructure;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.IntegrationTests;

[Collection("hrm")]
public class OrgImportTests(HrmFixture fx)
{
    [Theory]
    [InlineData("1c:main")]
    [InlineData("file:Bad Name")]
    public async Task Import_cannot_write_into_another_source(string source)
    {
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var file = OrgWorkbook.Sample("src-");

        var response = await hr.PostFile($"/api/v1/org/import?source={Uri.EscapeDataString(source)}", file, "org.xlsx");

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Bad_rows_are_reported_and_do_not_stop_the_import()
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var file = OrgWorkbook.Build(
            [new($"{tag}-D1", "Відділ А"), new($"{tag}-D2", "Відділ Б", $"{tag}-D1"), new($"{tag}-D3", "Відділ В", $"{tag}-NOPE")],
            [new($"{tag}-P1", "Аналітик"), new("", "Без ключа")],
            [new($"{tag}-U1", $"{tag}-D2", $"{tag}-P1", "1", "40000"), new($"{tag}-U2", $"{tag}-GONE", $"{tag}-P1", "1", "1"),
             new($"{tag}-U3", $"{tag}-D1", $"{tag}-P1", "abc", "1")],
            [new($"{tag}-E1", "Іваненко", "Іван", null, null, $"{tag}-U1", "1", "2024-01-15", "40000"),
             new($"{tag}-E2", "Петренко", "Петро", null, null, $"{tag}-U1", "7", "2024-01-15", "1"),
             new($"{tag}-E3", "Сидоренко", "Сидір", null, null, $"{tag}-U1", "1", "не дата", "1")]);

        var report = await hr.Read<JsonNode>(await hr.PostFile($"/api/v1/org/import?source=file:bad-{tag}", file, "bad.xlsx"));

        var errors = report["errors"]!.AsArray();
        errors.Select(e => e!["sheet"]!.GetValue<string>()).Order().ShouldBe(
            ["departments", "employees", "employees", "positions", "staffing_units", "staffing_units"]);
        report["processed"]!.GetValue<int>().ShouldBe(3 + 1 + 1 + 1);
        report["sheets"]!.AsArray().Single(s => s!["sheet"]!.GetValue<string>() == "employees")!["created"]!.GetValue<int>().ShouldBe(1);

        // Повторний імпорт оновлює записи за (source, ext_ref), а не дублює.
        var again = await hr.Read<JsonNode>(await hr.PostFile($"/api/v1/org/import?source=file:bad-{tag}", file, "bad.xlsx"));
        again["sheets"]!.AsArray().Sum(s => s!["created"]!.GetValue<int>()).ShouldBe(0);
        again["sheets"]!.AsArray().Sum(s => s!["updated"]!.GetValue<int>()).ShouldBe(6);

        // Звіт про помилки пишеться в аудит.
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var audit = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().AuditEntries
            .FirstAsync(a => a.EntityType == "OrgImport" && a.EntityId == report["importId"]!.GetValue<Guid>());
        audit.Changes.ShouldContain("departments");
    }

    [Fact]
    public async Task Department_paths_are_materialized_and_change_when_the_parent_changes()
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        Task<HttpResponseMessage> Import(string parentOfC) => hr.PostFile($"/api/v1/org/import?source=file:tree-{tag}",
            OrgWorkbook.Build([new($"{tag}-A", $"А {tag}"), new($"{tag}-B", $"Б {tag}", $"{tag}-A"), new($"{tag}-C", $"В {tag}", parentOfC)], [], [], []), "t.xlsx");

        await Import($"{tag}-B");
        var first = (await hr.Read<JsonNode>(await hr.Get("/api/v1/org/departments"))).AsArray().Where(d => d!["name"]!.GetValue<string>().EndsWith(tag)).ToList();
        var a = first.Single(d => d!["name"]!.GetValue<string>().StartsWith("А"));
        var c = first.Single(d => d!["name"]!.GetValue<string>().StartsWith("В"));
        c!["path"]!.GetValue<string>().ShouldStartWith(a!["path"]!.GetValue<string>());
        c["path"]!.GetValue<string>().Split('/', StringSplitOptions.RemoveEmptyEntries).Length.ShouldBe(3);

        await Import($"{tag}-A");
        var moved = (await hr.Read<JsonNode>(await hr.Get("/api/v1/org/departments"))).AsArray()
            .Single(d => d!["name"]!.GetValue<string>().StartsWith("В") && d["name"]!.GetValue<string>().EndsWith(tag));
        moved!["path"]!.GetValue<string>().Split('/', StringSplitOptions.RemoveEmptyEntries).Length.ShouldBe(2);
    }

    [Fact]
    public async Task Sensitive_fields_never_reach_the_audit_log()
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        var taxId = "93" + Random.Shared.NextInt64(10_000_000, 99_999_999);
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var file = OrgWorkbook.Build([new($"{tag}-D", "Відділ")], [new($"{tag}-P", "Посада")], [new($"{tag}-U", $"{tag}-D", $"{tag}-P", "1", null)],
            [new($"{tag}-E", "Тестенко", "Тест", null, null, $"{tag}-U", "1", "2024-01-01", null, null, taxId)]);
        (await hr.PostFile($"/api/v1/org/import?source=file:s-{tag}", file, "s.xlsx")).EnsureSuccessStatusCode();

        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var entries = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().AuditEntries
            .Where(a => a.EntityType == "Person").OrderByDescending(a => a.OccurredAt).Take(5).ToListAsync();
        entries.ShouldNotBeEmpty();
        entries.ShouldAllBe(e => !e.Changes.Contains(taxId));
        entries.ShouldContain(e => e.Changes.Contains("TaxId") && e.Changes.Contains("masked"));
    }

    [Fact]
    public async Task Import_requires_xlsx_with_the_expected_sheets()
    {
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));

        var notExcel = await hr.PostFile("/api/v1/org/import", [1, 2, 3], "x.xlsx");
        notExcel.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await notExcel.Content.ReadAsStringAsync()).ShouldContain("org_import_bad_file");

        var noSheets = OrgWorkbook.Build([new("a", "b")], [], [], []);
        using var wb = new ClosedXML.Excel.XLWorkbook(new MemoryStream(noSheets));
        wb.Worksheet("positions").Delete();
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        var response = await hr.PostFile("/api/v1/org/import", ms.ToArray(), "x.xlsx");
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).ShouldContain("org_import_missing_sheet");
    }

    [Fact]
    public async Task Sample_file_from_deploy_imports_without_errors()
    {
        var path = SampleFile.Path();
        if (Environment.GetEnvironmentVariable("GENERATE_SAMPLES") == "1")
        {
            await File.WriteAllBytesAsync(path, OrgWorkbook.Sample(forDeploy: true));
            await File.WriteAllBytesAsync(SampleFile.Path("absence-import.xlsx"), AbsenceWorkbook.Sample());
            await File.WriteAllBytesAsync(SampleFile.Path("military.xlsx"), MilitaryWorkbook.Sample());
            await File.WriteAllBytesAsync(SampleFile.Path("military.json"), MilitaryWorkbook.SampleJson());
        }

        File.Exists(path).ShouldBeTrue($"Немає {path}. Згенеруйте: GENERATE_SAMPLES=1 dotnet test");
        var tag = Guid.NewGuid().ToString("N")[..6];
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));

        var report = await hr.Read<JsonNode>(await hr.PostFile($"/api/v1/org/import?source=file:sample-{tag}", await File.ReadAllBytesAsync(path), "org-import.xlsx"));

        // Двоє працівників без дати прийому відхиляються навмисно: це зразок для правила «Немає дати прийому».
        report["errors"]!.AsArray().Count.ShouldBe(2);
        report["sheets"]!.AsArray().Select(s => s!["sheet"]!.GetValue<string>()).ShouldBe(["departments", "positions", "staffing_units", "employees", "employment_terms"]);
        report["processed"]!.GetValue<int>().ShouldBe(6 + 5 + 9 + 7 + 4);
    }
}

internal static class SampleFile
{
    public static string Path(string file = "org-import.xlsx")
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(System.IO.Path.Combine(dir.FullName, "deploy"))) dir = dir.Parent;
        return System.IO.Path.Combine(dir?.FullName ?? throw new DirectoryNotFoundException("Не знайдено корінь репозиторію"),
            "deploy", "local", "samples", file);
    }
}
