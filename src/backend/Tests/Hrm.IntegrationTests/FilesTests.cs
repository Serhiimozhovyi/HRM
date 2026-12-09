using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

[Collection("hrm")]
public class FilesTests(HrmFixture fx)
{
    private const string Api = "/api/v1/recruiting";

    private async Task<(Slice1Scenario S, Guid Candidate)> WithCandidate()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var candidate = await s.NewCandidate(s.RecruiterEast, "Файлов Кандидат");
        await s.Apply(s.RecruiterEast, vacancy, candidate);
        return (s, candidate);
    }

    private static string Url(Guid candidate, string kind = "resume") => $"{Api}/candidates/{candidate}/files?kind={kind}";

    [Fact]
    public async Task Uploaded_resume_is_scanned_stored_listed_on_the_candidate_and_served_back_byte_for_byte()
    {
        var (s, candidate) = await WithCandidate();
        var bytes = Slice1Scenario.Pdf("перший файл");

        var response = await s.RecruiterEast.PostUpload(Url(candidate), bytes, "Резюме Файлов.pdf", "text/html");
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var dto = await s.RecruiterEast.Read<JsonNode>(response);
        dto["kind"]!.GetValue<string>().ShouldBe("resume");
        dto["scanStatus"]!.GetValue<string>().ShouldBe("clean");
        dto["size"]!.GetValue<long>().ShouldBe(bytes.Length);
        var fileId = dto["fileId"]!.GetValue<Guid>();

        var served = await s.RecruiterEast.Get($"/api/v1/files/{fileId}");
        served.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await served.Content.ReadAsByteArrayAsync()).ShouldBe(bytes);
        // Тип віддається за розширенням, а не за заявленим клієнтом; без sniffing.
        served.Content.Headers.ContentType!.MediaType.ShouldBe("application/pdf");
        served.Headers.GetValues("X-Content-Type-Options").ShouldBe(["nosniff"]);
        served.Content.Headers.ContentDisposition!.DispositionType.ShouldBe("attachment");

        var card = await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Get($"{Api}/candidates/{candidate}"));
        card["files"]!.AsArray().Single()!["name"]!.GetValue<string>().ShouldBe("Резюме Файлов.pdf");
        (await fx.Sql<string>($"select sha256 as \"Value\" from files.file where id = '{fileId}'"))
            .ShouldBe(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)));

        // Назва файлу — персональні дані: у журналі змін лише факт.
        (await fx.Sql<int>("select count(*)::int as \"Value\" from audit.change_log where changes::text like '%Резюме Файлов%'")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from audit.change_log where entity_type = 'FileRecord' and entity_id = '{fileId}' and action = 'create'")).ShouldBe(1);
    }

    [Fact]
    public async Task File_is_served_only_to_users_who_may_see_the_candidate_and_hold_the_files_permission()
    {
        var (s, candidate) = await WithCandidate();
        var fileId = await s.UploadResume(s.RecruiterEast, candidate);

        (await s.RecruiterWest.Get($"/api/v1/files/{fileId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await s.Hr.Get($"/api/v1/files/{fileId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await s.Manager.Get($"/api/v1/files/{fileId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        // Без дозволу files.read — 403; з дозволом, але без доступу до власника (ІТ виконує задачі адаптації й має files.read
        // для своїх вкладень, проте кандидата не бачить) — 404, як для неіснуючого.
        var employee = fx.ClientFor(await fx.CreateUser("employee", ScopeKind.Own, null));
        (await employee.Get($"/api/v1/files/{fileId}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var itAdmin = fx.ClientFor(await fx.CreateUser("it_admin", ScopeKind.All, null));
        (await itAdmin.Get($"/api/v1/files/{fileId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await fx.Anonymous().Get($"/api/v1/files/{fileId}")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await s.Hr.Get($"/api/v1/files/{Guid.NewGuid()}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Файл власника без зареєстрованої політики недоступний нікому.
        var orphan = Guid.CreateVersion7();
        await fx.Exec($"insert into files.file (id, owner_module, owner_type, owner_id, name, content_type, size, sha256, storage_key, scan_status, created_at) values ('{orphan}', 'Psychology', 'consultation', gen_random_uuid(), 'x.pdf', 'application/pdf', 1, 'x', 'orphan/{orphan:N}', 'skipped', now())");
        (await s.Hr.Get($"/api/v1/files/{orphan}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Infected_file_is_rejected_with_422_and_neither_stored_nor_linked()
    {
        var (s, candidate) = await WithCandidate();
        var filesBefore = await fx.Sql<int>("select count(*)::int as \"Value\" from files.file");
        var linksBefore = await fx.Sql<int>("select count(*)::int as \"Value\" from recruit.candidate_file");

        var response = await s.RecruiterEast.PostUpload(Url(candidate, "other"),
            Encoding.ASCII.GetBytes("%PDF-1.4 EICAR-TEST virus"), "virus.pdf", "application/pdf");

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await response.Code()).ShouldBe("file_infected");
        (await fx.Sql<int>("select count(*)::int as \"Value\" from files.file")).ShouldBe(filesBefore);
        (await fx.Sql<int>("select count(*)::int as \"Value\" from recruit.candidate_file")).ShouldBe(linksBefore);
        (await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Get($"{Api}/candidates/{candidate}")))["files"]!.AsArray().ShouldBeEmpty();
    }

    [Fact]
    public async Task Scanner_outage_rejects_the_upload_and_a_disabled_antivirus_toggle_marks_files_skipped()
    {
        var (s, candidate) = await WithCandidate();

        var down = await s.RecruiterEast.PostUpload(Url(candidate), Encoding.ASCII.GetBytes("%PDF-1.4 SCANNER-DOWN"), "cv.pdf");
        down.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        (await down.Code()).ShouldBe("file_scan_unavailable");

        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'files.antivirus'");
        try
        {
            var response = await s.RecruiterEast.PostUpload(Url(candidate), Slice1Scenario.Pdf("без антивірусу"), "cv2.pdf");
            response.StatusCode.ShouldBe(HttpStatusCode.Created);
            (await s.RecruiterEast.Read<JsonNode>(response))["scanStatus"]!.GetValue<string>().ShouldBe("skipped");
        }
        finally { await fx.Exec("update settings.feature_toggle set enabled = true where key = 'files.antivirus'"); }
    }

    [Fact]
    public async Task Size_type_and_content_limits_are_enforced()
    {
        var (s, candidate) = await WithCandidate();

        // Тип за розширенням.
        var exe = await s.RecruiterEast.PostUpload(Url(candidate), Encoding.ASCII.GetBytes("MZ binary"), "cv.exe");
        exe.StatusCode.ShouldBe(HttpStatusCode.UnsupportedMediaType);
        (await exe.Code()).ShouldBe("file_type_not_allowed");
        (await s.RecruiterEast.PostUpload(Url(candidate), Slice1Scenario.Pdf(), "noextension")).StatusCode.ShouldBe(HttpStatusCode.UnsupportedMediaType);
        // Вміст не відповідає розширенню.
        var fake = await s.RecruiterEast.PostUpload(Url(candidate), Encoding.ASCII.GetBytes("<html>not a pdf</html>"), "cv.pdf", "application/pdf");
        fake.StatusCode.ShouldBe(HttpStatusCode.UnsupportedMediaType);
        (await fake.Code()).ShouldBe("file_content_mismatch");
        // Порожній файл і некоректний вид.
        (await s.RecruiterEast.PostUpload(Url(candidate), [], "cv.pdf")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await s.RecruiterEast.PostUpload(Url(candidate, "passport"), Slice1Scenario.Pdf(), "cv.pdf")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // Розмір — з Settings (files.max-bytes), ліміт діє без перезапуску.
        await fx.Exec("update settings.setting set value = '1000' where key = 'files.max-bytes'");
        try
        {
            var big = await s.RecruiterEast.PostUpload(Url(candidate), Slice1Scenario.Pdf(new string('x', 2000)), "big.pdf");
            big.StatusCode.ShouldBe(HttpStatusCode.RequestEntityTooLarge);
            (await big.Code()).ShouldBe("file_too_large");
            (await s.RecruiterEast.PostUpload(Url(candidate), Slice1Scenario.Pdf("мало"), "small.pdf")).StatusCode.ShouldBe(HttpStatusCode.Created);
        }
        finally { await fx.Exec("update settings.setting set value = '20971520' where key = 'files.max-bytes'"); }

        // Дозволені типи теж із Settings.
        await fx.Exec("update settings.setting set value = 'docx' where key = 'files.allowed-extensions'");
        try
        {
            (await s.RecruiterEast.PostUpload(Url(candidate), Slice1Scenario.Pdf(), "cv.pdf")).StatusCode.ShouldBe(HttpStatusCode.UnsupportedMediaType);
        }
        finally { await fx.Exec("update settings.setting set value = 'pdf,doc,docx,rtf,odt,jpg,png' where key = 'files.allowed-extensions'"); }

        // Прийнятні формати: png, jpg, docx.
        (await s.RecruiterEast.PostUpload(Url(candidate), [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A], "scan.png")).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await s.RecruiterEast.PostUpload(Url(candidate), [0xFF, 0xD8, 0xFF, 0xE0, 0x00], "photo.JPG")).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await s.RecruiterEast.PostUpload(Url(candidate), Zip("[Content_Types].xml"), "cv.docx")).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await s.RecruiterEast.PostUpload(Url(candidate), Zip("mimetype"), "cv.odt")).StatusCode.ShouldBe(HttpStatusCode.Created);
        // Ім'я зі шляхом зводиться до імені файлу.
        var traversal = await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.PostUpload(Url(candidate), Slice1Scenario.Pdf("t"), "../../etc/cv.pdf"));
        traversal["name"]!.GetValue<string>().ShouldBe("cv.pdf");
    }

    [Fact]
    public async Task Docx_and_odt_must_be_real_zip_containers_with_the_format_marker()
    {
        var (s, candidate) = await WithCandidate();

        // PK-сигнатура без справжнього zip, zip без маркера формату й чужий маркер відхиляються.
        foreach (var (bytes, name) in new (byte[], string)[]
                 {
                     ([0x50, 0x4B, 0x03, 0x04, 0x00], "fake.docx"), ([0x50, 0x4B, 0x03, 0x04, 0x00], "fake.odt"),
                     (Zip("readme.txt"), "plain.docx"), (Zip("mimetype"), "wrong.docx"), (Zip("[Content_Types].xml"), "wrong.odt")
                 })
        {
            var response = await s.RecruiterEast.PostUpload(Url(candidate), bytes, name);
            response.StatusCode.ShouldBe(HttpStatusCode.UnsupportedMediaType, name);
            (await response.Code()).ShouldBe("file_content_mismatch", name);
        }
    }

    internal static byte[] Zip(params string[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
            foreach (var entry in entries)
                using (var writer = new StreamWriter(zip.CreateEntry(entry).Open())) writer.Write("x");
        return ms.ToArray();
    }

    [Fact]
    public async Task Only_roles_with_candidate_write_can_upload()
    {
        var (s, candidate) = await WithCandidate();

        (await s.Manager.PostUpload(Url(candidate), Slice1Scenario.Pdf(), "cv.pdf")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await s.RecruiterEast.PostUpload($"{Api}/candidates/{Guid.NewGuid()}/files", Slice1Scenario.Pdf(), "cv.pdf")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}
