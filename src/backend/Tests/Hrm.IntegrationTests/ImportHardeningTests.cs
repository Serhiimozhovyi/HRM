using System.IO.Compression;
using System.Net;
using ClosedXML.Excel;
using Hrm.Modules.Org.Application;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

[Collection("hrm")]
public class ImportHardeningTests(HrmFixture fx)
{
    private static byte[] Zip(int entries, int bytesPerEntry)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            for (var i = 0; i < entries; i++)
            {
                using var s = zip.CreateEntry($"e{i}.xml", CompressionLevel.SmallestSize).Open();
                s.Write(new byte[bytesPerEntry]);
            }
        return ms.ToArray();
    }

    [Fact]
    public void Guard_rejects_a_zip_bomb_by_ratio()
    {
        using var stream = new MemoryStream(Zip(1, 20 * 1024 * 1024));
        stream.Length.ShouldBeLessThan(200 * 1024);

        Should.Throw<Hrm.Platform.Domain.AppException>(() => XlsxGuard.Check(stream)).Code.ShouldBe("org_import_unsafe_file");
    }

    [Fact]
    public void Guard_rejects_too_many_entries_and_too_much_uncompressed_data()
    {
        using var many = new MemoryStream(Zip(XlsxGuard.MaxEntries + 1, 10));
        Should.Throw<Hrm.Platform.Domain.AppException>(() => XlsxGuard.Check(many)).Code.ShouldBe("org_import_unsafe_file");

        // 120 МБ суми з коефіцієнтом стиснення нижче порога на запис — упирається саме в загальний ліміт.
        var random = new byte[2 * 1024 * 1024];
        new Random(1).NextBytes(random);
        using var big = new MemoryStream();
        using (var zip = new ZipArchive(big, ZipArchiveMode.Create, leaveOpen: true))
            for (var i = 0; i < 6; i++)
            {
                using var s = zip.CreateEntry($"e{i}.bin", CompressionLevel.NoCompression).Open();
                for (var k = 0; k < 10; k++) s.Write(random);
            }
        big.Position = 0;
        Should.Throw<Hrm.Platform.Domain.AppException>(() => XlsxGuard.Check(big)).Code.ShouldBe("org_import_unsafe_file");
    }

    [Fact]
    public void Guard_accepts_a_normal_workbook_and_rewinds_the_stream()
    {
        using var stream = new MemoryStream(OrgWorkbook.Sample("g-"));

        XlsxGuard.Check(stream);

        stream.Position.ShouldBe(0);
    }

    [Fact]
    public async Task Bomb_over_http_is_rejected_before_parsing()
    {
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));

        var response = await hr.PostFile("/api/v1/org/import?source=file:bomb", Zip(1, 30 * 1024 * 1024), "bomb.xlsx");

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.Code()).ShouldBe("org_import_unsafe_file");
    }

    [Fact]
    public async Task Sheet_with_too_many_rows_is_rejected_with_a_clear_error()
    {
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        using var wb = new XLWorkbook(new MemoryStream(OrgWorkbook.Sample("rows-")));
        wb.Worksheet("positions").Cell(XlsxGuard.MaxRowsPerSheet + 5, 1).Value = "x";
        using var ms = new MemoryStream();
        wb.SaveAs(ms);

        var response = await hr.PostFile("/api/v1/org/import?source=file:rows", ms.ToArray(), "rows.xlsx");

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.Code()).ShouldBe("org_import_too_many_rows");
        (await fx.Sql<int>("select count(*)::int as \"Value\" from org.department where source = 'file:rows'")).ShouldBe(0);
    }

    [Fact]
    public async Task Failure_in_the_last_stage_leaves_nothing_committed()
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        var source = $"file:atomic-{tag}";
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        // Прізвище довше за 100 символів: відділи, посади й штатні одиниці вже збережено, а працівники падають у БД.
        var file = OrgWorkbook.Build(
            [new($"{tag}-D1", "Відділ А")],
            [new($"{tag}-P1", "Аналітик")],
            [new($"{tag}-U1", $"{tag}-D1", $"{tag}-P1", "1", "40000")],
            [new($"{tag}-E1", new string('Я', 150), "Іван", null, null, $"{tag}-U1", "1", "2024-01-15", "40000")]);

        var response = await hr.PostFile($"/api/v1/org/import?source={source}", file, "atomic.xlsx");

        response.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        foreach (var table in new[] { "department", "position", "staffing_unit", "person", "employment", "enterprise" })
            (await fx.Sql<int>($"select count(*)::int as \"Value\" from org.{table} where source = '{source}'")).ShouldBe(0, table);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from platform.outbox_message where type = 'org.imported' and payload->>'Source' = '{source}'")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from audit.change_log where changes::text like '%{source}%'")).ShouldBe(0);

        // Той самий файл із коректним прізвищем імпортується повністю.
        var ok = OrgWorkbook.Build(
            [new($"{tag}-D1", "Відділ А")], [new($"{tag}-P1", "Аналітик")],
            [new($"{tag}-U1", $"{tag}-D1", $"{tag}-P1", "1", "40000")],
            [new($"{tag}-E1", "Іваненко", "Іван", null, null, $"{tag}-U1", "1", "2024-01-15", "40000")]);
        (await hr.PostFile($"/api/v1/org/import?source={source}", ok, "ok.xlsx")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from org.employment where source = '{source}'")).ShouldBe(1);
    }
}
