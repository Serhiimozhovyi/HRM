using System.Net;
using System.Text.Json.Nodes;
using Hrm.Modules.Psychology.Infrastructure;
using Hrm.Platform.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.IntegrationTests;

/// <summary>
/// Звіти служби (TDD reporting-export, PR 3; БВ-12, БВ-19): профілі HR, служби й психолога, пороги, журнал перегляду. Дані вигадані, за
/// лютий — квітень 2019 року — у цьому періоді немає рядків інших тестів.
/// </summary>
[Collection("hrm")]
public class PsychReportsTests(HrmFixture fx) : IAsyncLifetime
{
    private const string B = PsychHarness.Base;
    private const string Feb = "period=month&from=2019-02-01";
    private const string Mar = "period=month&from=2019-03-01";
    private const string Apr = "period=month&from=2019-04-01";
    private static readonly Guid A = Guid.Parse("5e0a7c12-0000-4000-8000-00000000e001");
    private static readonly Guid Small = Guid.Parse("5e0a7c12-0000-4000-8000-00000000e002");
    private readonly PsychHarness _psych = new(fx);
    private PsychUser _first = null!;
    private PsychUser _second = null!;
    private ApiClient _hr = null!;
    private ApiClient _lead = null!;

    private static Guid Id(char kind, int n) => Guid.Parse($"5e0a7c12-0000-4000-8000-0000000{kind}{n:D4}");

    public async ValueTask InitializeAsync()
    {
        _first = await _psych.NewPsychologist();
        _second = await _psych.NewPsychologist();
        _hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        _lead = await _psych.Lead();
        await Cleanup();
        await Seed();
    }

    public async ValueTask DisposeAsync()
    {
        await fx.Exec("""
            update settings.feature_toggle set enabled = true where key in ('psych.reports', 'psych.stats', 'psych.assessments', 'psych.groups');
            grant select, insert on psych.access_log to hrm_psych;
            """);
        await Cleanup();
    }

    private Task Cleanup() => fx.Exec($"""
        delete from psych.consultation where enterprise_id in ('{A}', '{Small}');
        delete from psych.assessment where enterprise_id in ('{A}', '{Small}');
        delete from psych.group_participant where event_id in ('{Id('a', 1)}', '{Id('a', 2)}', '{Id('a', 3)}');
        delete from psych.group_event where id in ('{Id('a', 1)}', '{Id('a', 2)}', '{Id('a', 3)}');
        delete from psych.client where enterprise_id in ('{A}', '{Small}');
        delete from org.enterprise where id in ('{A}', '{Small}');
        """);

    /// <summary>
    /// Клієнти 1–12 — підприємство А (Цех 6, Офіс 4, Склад 2), 13–18 — мале Б. Лютий: А — 12 (ветерани 1–5), Б — 3 (ветеран один).
    /// Квітень: лише А — 9 ветеранів і 3 працівники; БСТ з 3 учасниками, тренінг з 9.
    /// Березень: А — 12, Б — 6; діагностики А — 6 кандидатів (співбесіди — 5 з них), Б — 2; один тренінг з 6 учасниками А.
    /// </summary>
    private async Task Seed()
    {
        using var scope = fx.Factory.Services.CreateScope();
        var crypto = scope.ServiceProvider.GetRequiredService<PsychCrypto>();
        string Department(int n) => n <= 6 ? "Цех" : n <= 10 ? "Офіс" : n <= 12 ? "Склад" : "Відділ Б";
        var clients = Enumerable.Range(1, 18).Select(n =>
            $"('{Id('c', n)}', 'test', 'test', '{crypto.ProtectJson("client", Id('c', n), "org", new OrgSnapshot(null, Department(n), null, "manual"))}', '{(n <= 12 ? A : Small)}', 'employee', 1, now(), 'psychologist', now())");
        string Consultation(int id, int client, string date, Guid staff, bool veteran) =>
            $"('{Id('d', id)}', '{Id('c', client)}', '{staff}', '{date}', '{date}T09:00:00Z', 'online', 'primary', '{(veteran ? "veteran" : "employee")}', {(veteran ? "'adaptation'" : "null")}, 60, 'final', '{(client <= 12 ? A : Small)}', now())";
        var consultations = Enumerable.Range(1, 15).Select(n => Consultation(n, n, $"2019-02-{n:D2}", _first.StaffId, n <= 5 || n == 13))
            .Concat(Enumerable.Range(1, 18).Select(n => Consultation(100 + n, n, $"2019-03-{n:D2}", n <= 12 ? _first.StaffId : _second.StaffId, false)))
            .Concat(Enumerable.Range(1, 12).Select(n => Consultation(200 + n, n, $"2019-04-{n:D2}", _first.StaffId, n <= 9)));
        var cards = Enumerable.Range(1, 8).Select(n =>
            $"('{Id('f', n)}', 'diagnostics', 'reports-test-{n}', 'test', 'test', 'test', '{(n <= 6 ? A : Small)}', '{_first.StaffId}', '2019-03-10', 1, now(), 'psychologist_written', 'recommended', 'final', 1, now())");
        string Procedure(int id, int card, string type, string conclusion) =>
            $"('{Id('b', id)}', '{Id('f', card)}', '{type}', '{_first.StaffId}', '2019-03-10', 1, now(), 'psychologist_written', '{conclusion}', 'final', 1, now())";
        var procedures = Enumerable.Range(1, 8).Select(n => Procedure(n, n, "diagnostics", n == 6 ? "not_recommended" : "recommended"))
            .Concat(Enumerable.Range(1, 5).Select(n => Procedure(10 + n, n, "interview", "recommended")));
        await fx.Exec($"""
            insert into org.enterprise (id, name, source, ext_ref, created_at) values
              ('{A}', 'Вигадане А', 'test:reports', '{A:N}', now()), ('{Small}', 'Вигадане Б', 'test:reports', '{Small:N}', now());
            insert into psych.client (id, identity_protected, name_protected, org_snapshot_protected, enterprise_id, category, consent_version, consent_at, consent_source, created_at) values
            {string.Join(",\n", clients)};
            insert into psych.consultation (id, client_id, staff_id, held_on, starts_at, format, visit_type, category, veteran_stage, duration_min, status, enterprise_id, created_at) values
            {string.Join(",\n", consultations)};
            insert into psych.consultation_topic (consultation_id, topic_code) select id, 'stress' from psych.consultation where enterprise_id = '{A}' and held_on < '2019-03-01';
            insert into psych.assessment (id, activity_type, application_hash, identity_protected, candidate_name_protected, snapshot_protected, enterprise_id, staff_id, held_on, consent_version, consent_at,
              consent_source, conclusion, status, revision, created_at) values
            {string.Join(",\n", cards)};
            insert into psych.assessment_procedure (id, assessment_id, activity_type, staff_id, held_on, consent_version, consent_at, consent_source, conclusion, status, revision, created_at) values
            {string.Join(",\n", procedures)};
            insert into psych.group_event (id, kind, title, host_staff_id, starts_at, ends_at, format, audience_enterprise_ids, self_registration, status, held_count, taken, waitlist_next, feedback_count, created_at)
              values ('{Id('a', 1)}', 'training', 'Вигаданий тренінг', '{_first.StaffId}', '2019-03-12T09:00:00Z', '2019-03-12T11:00:00Z', 'in_person', array[]::uuid[], false, 'held', 8, 6, 1, 0, now()),
              ('{Id('a', 2)}', 'bst_group', 'Вигаданий сеанс', '{_first.StaffId}', '2019-04-12T09:00:00Z', '2019-04-12T10:00:00Z', 'in_person', array[]::uuid[], false, 'held', 3, 3, 1, 0, now()),
              ('{Id('a', 3)}', 'training', 'Вигаданий тренінг', '{_first.StaffId}', '2019-04-13T09:00:00Z', '2019-04-13T10:00:00Z', 'in_person', array[]::uuid[], false, 'held', 9, 9, 1, 0, now());
            insert into psych.group_participant (id, event_id, client_id, status, source, consent_version, consent_source, created_at)
              select gen_random_uuid(), '{Id('a', 1)}', id, 'attended', 'staff', 1, 'psychologist', now() from psych.client where id in ({string.Join(',', Enumerable.Range(1, 6).Select(n => $"'{Id('c', n)}'"))});
            insert into psych.group_participant (id, event_id, client_id, status, source, consent_version, consent_source, created_at)
              select gen_random_uuid(), case when id in ('{Id('c', 1)}', '{Id('c', 2)}', '{Id('c', 3)}') then '{Id('a', 2)}'::uuid else '{Id('a', 3)}'::uuid end, id, 'attended', 'staff', 1, 'psychologist', now()
              from psych.client where enterprise_id = '{A}';
            """);
    }

    private static async Task<JsonNode> Get(ApiClient client, string url)
    {
        var response = await client.Get($"{B}/{url}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await client.Read<JsonNode>(response);
    }

    private static JsonArray Rows(JsonNode report, string section) => report["sections"]!.AsArray().Single(s => s!["key"]!.GetValue<string>() == section)!["rows"]!.AsArray();

    /// <summary>Клітинки рядка: число або null для прихованої.</summary>
    private static decimal?[] Cells(JsonNode report, string section, string row)
    {
        var cells = Rows(report, section).Single(r => r!["key"]!.GetValue<string>() == row)!["cells"]!.AsArray();
        foreach (var c in cells) (c!["value"] is null).ShouldBe(c["suppressed"]!.GetValue<bool>());
        return cells.Select(c => c!["value"]?.GetValue<decimal>()).ToArray();
    }

    [Fact]
    public async Task Hr_sees_enterprises_with_the_threshold_and_departments_without_the_names_of_small_ones()
    {
        var report = await Get(_hr, $"stats/reports/consultations?{Feb}");
        report["profile"]!.GetValue<string>().ShouldBe("hr");
        report["to"]!.GetValue<string>().ShouldBe("2019-02-28");
        // Консультації, клієнти, повторні (0 видно, як у /stats), працівники, ветерани, очно (нікого = як мало), онлайн, телефоном.
        Cells(report, "enterprises", A.ToString()).ShouldBe([12, 12, 0, 7, 5, null, 12, null]);
        Cells(report, "enterprises", Small.ToString()).ShouldAllBe(c => c == null);
        var departments = Rows(report, "departments").Where(r => r!["key"]!.GetValue<string>().StartsWith(A.ToString())).ToList();
        departments.Select(d => d!["label"]!.GetValue<string>()).ShouldBe(["Цех", "Інші підрозділи (малі групи)"]);
        Cells(report, "departments", $"{A}:0").ShouldBe([6, 6]);
        Cells(report, "departments", $"{A}:other").ShouldBe([null, null]);

        var text = report.ToJsonString(new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        foreach (var hidden in new[] { "Офіс", "Склад", "Відділ Б", _first.Name, _first.StaffId.ToString() }) text.ShouldNotContain(hidden);
        report["sections"]!.AsArray().Select(s => s!["key"]!.GetValue<string>()).ShouldBe(["enterprises", "topics", "departments"]);
    }

    [Fact]
    public async Task Hr_report_repeats_the_numbers_of_stats()
    {
        foreach (var query in new[] { Feb, Mar, "period=quarter&from=2019-01-01" })
        {
            var stats = (await Get(_hr, $"stats?{query}"))["enterprises"]!.AsArray();
            var report = await Get(_hr, $"stats/reports/consultations?{query}");
            foreach (var id in new[] { A, Small })
            {
                var expected = stats.Single(e => e!["enterpriseId"]!.GetValue<Guid>() == id)!;
                var cells = Cells(report, "enterprises", id.ToString());
                cells[0].ShouldBe(expected["consultations"]?.GetValue<decimal>());
                cells[1].ShouldBe(expected["uniqueClients"]?.GetValue<decimal>());
                cells[4].ShouldBe(expected["byCategory"]?["veteran"]?["value"]?.GetValue<decimal>());
            }
        }
    }

    [Fact]
    public async Task Service_report_hides_what_minus_the_hr_report_would_reveal()
    {
        var february = await Get(_lead, $"reports/consultations?{Feb}");
        february["profile"]!.GetValue<string>().ShouldBe("service");
        // HR бачить 12 клієнтів і 5 ветеранів підприємства А. «15 − 12» і «6 − 5» відкрили б малу групу підприємства Б.
        Cells(february, "totals", "consultations").ShouldBe([15]);
        Cells(february, "totals", "clients").ShouldBe([null]);
        Cells(february, "category", "veteran").ShouldBe([null]);
        Cells(february, "category", "employee").ShouldBe([null]);
        Cells(february, "veteranStage", "adaptation").ShouldBe([null]);
        // Загальна кількість видна, тож поруч із прихованим Б ховається й А.
        Cells(february, "enterprises", A.ToString()).ShouldBe([null, null]);
        Rows(february, "departments").Count.ShouldBe(0);

        var march = await Get(_lead, $"reports/consultations?{Mar}");
        Cells(march, "totals", "clients").ShouldBe([18]);
        Cells(march, "category", "employee").ShouldBe([18]);
        Cells(march, "enterprises", Small.ToString()).ShouldBe([6, 6]);
        Cells(march, "staff", _first.StaffId.ToString()).ShouldBe([12, 12]);
        Cells(march, "staff", _second.StaffId.ToString()).ShouldBe([6, 6]);
    }

    [Fact]
    public async Task Psychologist_sees_only_own_activity_without_the_threshold_and_with_free_periods()
    {
        var own = await Get(_second.Client, $"reports/activity?{Mar}");
        own["profile"]!.GetValue<string>().ShouldBe("own");
        Cells(own, "totals", "consultations").ShouldBe([6]);
        Cells(own, "totals", "diagnostics").ShouldBe([0]);
        own["sections"]!.AsArray().ShouldNotContain(s => s!["key"]!.GetValue<string>() == "staff");
        own.ToJsonString().ShouldNotContain(_first.StaffId.ToString());

        var week = await Get(_first.Client, "reports/consultations?period=week&from=2019-02-13");
        (week["from"]!.GetValue<string>(), week["to"]!.GetValue<string>()).ShouldBe(("2019-02-11", "2019-02-17"));
        Cells(week, "totals", "clients").ShouldBe([5]);
        Cells(week, "category", "veteran").ShouldBe([1]);
        Cells(await Get(_first.Client, "reports/consultations?period=custom&from=2019-02-01&to=2019-02-02"), "totals", "clients").ShouldBe([2]);

        // Довільні межі під порогом дозволили б відняти період від періоду.
        foreach (var response in new[]
                 {
                     await _lead.Get($"{B}/reports/consultations?period=week&from=2019-02-13"), await _hr.Get($"{B}/stats/reports/consultations?period=custom&from=2019-02-01"),
                     await _first.Client.Get($"{B}/reports/consultations?period=custom&from=2019-02-01&to=2020-02-03")
                 })
            response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Candidate_and_group_reports_count_procedures_separately_and_people_once()
    {
        var hr = await Get(_hr, $"stats/reports/diagnostics?{Mar}");
        // 6 діагностик; один «не рекомендовано» прихований і тягне за собою «рекомендовано» (інакше 6 − 5 = 1).
        Cells(hr, "enterprises", A.ToString()).ShouldBe([6, 6, null, null, null]);
        Cells(hr, "enterprises", Small.ToString()).ShouldAllBe(c => c == null);

        var activity = await Get(_lead, $"reports/activity?{Mar}");
        Cells(activity, "totals", "diagnostics").ShouldBe([8]);
        Cells(activity, "totals", "interviews").ShouldBe([5]);
        // «Унікальні» мінус п'ятеро зі співбесідою = троє лише з діагностикою.
        Cells(activity, "totals", "candidates").ShouldBe([null]);
        Cells(activity, "totals", "trainings").ShouldBe([1]);
        Cells(activity, "totals", "trainingsParticipants").ShouldBe([6]);
        Cells(await Get(_first.Client, $"reports/activity?{Mar}"), "totals", "candidates").ShouldBe([8]);

        var trainings = await Get(_lead, $"reports/trainings?{Mar}");
        Cells(trainings, "kinds", "training").ShouldBe([1, 8, 6, 2]);
        Cells(await Get(_hr, $"stats/reports/trainings?{Mar}"), "enterprises", $"{A}:training").ShouldBe([1, 6]);
        Cells(await Get(_hr, $"stats/reports/activity?{Mar}"), "enterprises", A.ToString()).ShouldBe([12, 12, null, null, 1, 6, 6, 5]);
    }

    [Fact]
    public async Task Sections_of_one_report_do_not_reveal_each_other()
    {
        var consultations = await Get(_lead, $"reports/consultations?{Apr}");
        Cells(consultations, "totals", "clients").ShouldBe([12]);
        // Троє працівників приховані разом з ветеранами; етапи (9 «адаптація») дали б 12 − 9 = 3.
        Cells(consultations, "category", "veteran").ShouldBe([null]);
        Cells(consultations, "veteranStage", "adaptation").ShouldBe([null]);

        // БСТ (3 учасники) приховано разом з тренінгом (9): ні учасники, ні відвідування, ні зведений звіт їх не показують.
        Cells(await Get(_lead, $"reports/trainings?{Apr}"), "kinds", "training").ShouldBe([1, null, null, 1]);
        Cells(await Get(_lead, $"reports/bst?{Apr}"), "kinds", "bst_group").ShouldBe([1, null, null, 1]);
        var activity = await Get(_lead, $"reports/activity?{Apr}");
        Cells(activity, "totals", "trainingsParticipants").ShouldBe([null]);
        Cells(activity, "totals", "bstParticipants").ShouldBe([null]);
        Cells(await Get(_hr, $"stats/reports/activity?{Apr}"), "enterprises", A.ToString()).ShouldBe([12, 12, null, null, null, null, null, null]);

        // Ведучий свої числа бачить.
        Cells(await Get(_first.Client, $"reports/bst?{Apr}"), "kinds", "bst_group").ShouldBe([1, 3, 3, 1]);
        (await _lead.Get($"{B}/reports/activity?period=year&from=9999-12-31")).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Each_profile_needs_its_own_permission_and_the_toggle()
    {
        (await _hr.Get($"{B}/reports/activity")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await _first.Client.Get($"{B}/stats/reports/activity")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await _lead.Get($"{B}/reports/unknown")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'psych.assessments'");
        (await _lead.Get($"{B}/reports/diagnostics?{Mar}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        Rows(await Get(_lead, $"reports/activity?{Mar}"), "totals").ShouldNotContain(r => r!["key"]!.GetValue<string>() == "diagnostics");

        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'psych.reports'");
        (await _lead.Get($"{B}/reports/activity")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await _hr.Get($"{B}/stats/reports/activity")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await _hr.Get($"{B}/stats?{Feb}")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Every_view_is_logged_first_and_a_failed_log_returns_no_data()
    {
        await Get(_hr, $"stats/reports/bst?{Feb}");
        var log = (await Get(_lead, "access-log?entityType=report")).AsArray();
        var entry = log.First(r => r!["staffKind"]!.GetValue<string>() == "hr")!;
        entry["action"]!.GetValue<string>().ShouldBe("list");
        entry["entityIds"]!.AsArray().Count.ShouldBe(0);
        entry["reason"]!.GetValue<string>().ShouldBe("""{"code":"bst","profile":"hr","period":"month","from":"2019-02-01","to":"2019-02-28"}""");
        // Звичайний психолог чужих переглядів звітів не бачить.
        (await Get(_first.Client, "access-log?entityType=report")).AsArray().Count.ShouldBe(0);

        await fx.Exec("revoke insert on psych.access_log from hrm_psych");
        foreach (var response in new[] { await _hr.Get($"{B}/stats/reports/consultations?{Feb}"), await _lead.Get($"{B}/reports/consultations?{Feb}") })
        {
            response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
            (await response.Content.ReadAsStringAsync()).ShouldNotContain("sections");
        }
    }

    [Fact]
    public async Task Export_gives_the_numbers_of_the_screen_and_is_logged_with_its_hash()
    {
        object Body(string format, string from = "2019-02-01") => new { filters = new { period = "month", from }, format };
        var screen = await Get(_hr, $"stats/reports/consultations?{Feb}");
        var response = await _hr.Post($"{B}/stats/reports/consultations/export", Body("xlsx"));
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        response.Content.Headers.ContentDisposition!.FileName.ShouldBe("psych-consultations-2019-02-01-2019-02-28.xlsx");
        var xlsx = await response.Content.ReadAsByteArrayAsync();
        using (var wb = new ClosedXML.Excel.XLWorkbook(new MemoryStream(xlsx)))
        {
            var ws = wb.Worksheet(1);
            ws.Cell(2, 1).GetString().ShouldBe("Конфіденційно. Агрегати без персональних даних.");
            string[] Line(string label) => ws.RowsUsed().First(r => r.Cell(1).GetString() == label).Cells(2, 9).Select(c => c.GetString()).ToArray();
            Line("Вигадане А").ShouldBe(Cells(screen, "enterprises", A.ToString()).Select(v => v is { } n ? n.ToString("0") : "< 5"));
            Line("Вигадане Б").ShouldAllBe(v => v == "< 5");
            var all = string.Join('\n', ws.CellsUsed().Select(c => c.GetString()));
            foreach (var hidden in new[] { "Офіс", "Склад", "Відділ Б" }) all.ShouldNotContain(hidden);
        }
        var entry = (await Get(_lead, "access-log?entityType=report")).AsArray().First(r => r!["action"]!.GetValue<string>() == "export")!;
        var reason = JsonNode.Parse(entry["reason"]!.GetValue<string>())!;
        reason["sha256"]!.GetValue<string>().ShouldBe(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(xlsx)));
        (reason["format"]!.GetValue<string>(), reason["filters"]!["profile"]!.GetValue<string>()).ShouldBe(("xlsx", "hr"));
        reason["rowCount"]!.GetValue<int>().ShouldBe(screen["sections"]!.AsArray().Sum(s => s!["rows"]!.AsArray().Count));

        var pdf = await _lead.Post($"{B}/reports/activity/export", Body("pdf"));
        pdf.StatusCode.ShouldBe(HttpStatusCode.OK, await pdf.Content.ReadAsStringAsync());
        pdf.Content.Headers.ContentType!.MediaType.ShouldBe("application/pdf");
    }

    [Fact]
    public async Task Export_keeps_the_rights_the_hourly_limit_and_the_log()
    {
        var body = new { filters = new { period = "month", from = "2019-02-01" }, format = "xlsx" };
        (await _hr.Post($"{B}/reports/activity/export", body)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await _first.Client.Post($"{B}/stats/reports/activity/export", body)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await _hr.Post($"{B}/stats/reports/activity/export", new { body.filters, format = "csv" })).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await _hr.Post($"{B}/stats/reports/activity/export", new { filters = new { period = "week", from = "2019-02-01" }, format = "pdf" })).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

        await fx.Exec("""
            insert into psych.access_log (id, user_id, staff_kind, action, entity_type, entity_ids, occurred_at)
              select gen_random_uuid(), user_id, staff_kind, 'export', 'report', array[]::uuid[], now() - interval '30 minutes' from psych.staff s, generate_series(1, 20), (select 'psychologist' as staff_kind) k where s.id = '
            """.TrimEnd() + $"{_second.StaffId}'");
        var limited = await _second.Client.Post($"{B}/reports/activity/export", body);
        limited.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        (await limited.Code()).ShouldBe("report_export_limit");
        (await _first.Client.Post($"{B}/reports/activity/export", body)).StatusCode.ShouldBe(HttpStatusCode.OK);

        await fx.Exec("revoke insert on psych.access_log from hrm_psych");
        var failed = await _hr.Post($"{B}/stats/reports/activity/export", body);
        failed.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        failed.Content.Headers.ContentDisposition.ShouldBeNull();
    }
}
