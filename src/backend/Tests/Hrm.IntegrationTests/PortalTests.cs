extern alias publichost;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Hrm.Modules.CandidatePortal.Contracts;
using Hrm.Modules.Settings.Infrastructure;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Hrm.IntegrationTests;

/// <summary>Кандидатська анкета (зріз 2): посилання, код, сесія, автозбереження, подання, перевірка, експорт, ретенція, ролі БД.</summary>
[Collection("hrm")]
public sealed partial class PortalTests(HrmFixture fx)
{
    private const string Api = "/api/v1/portal";
    private const string Pub = "/public/v1/questionnaire";
    private const string TaxId = "1234567899";
    private const string OtherTaxId = "2345678919";
    private const string PassportNumber = "987654321";
    private const string BirthDate = "1990-05-15";

    [GeneratedRegex(@"/q#([A-Za-z0-9_-]{43})")]
    private static partial Regex LinkRegex();

    [GeneratedRegex(@"\b(\d{6})\b")]
    private static partial Regex CodeRegex();

    /// <summary>Заявка кандидата на етапі security_check з надісланою анкетою (посилання лежить у листі).</summary>
    private sealed record Flow(Slice1Scenario S, Guid Application, Guid Candidate, string Email, Guid Questionnaire, string Token);

    private async Task<Flow> Start(bool west = false, string? email = null)
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy(west: west);
        var candidate = await s.NewCandidate(s.Hr, "Кандидатенко Іван Петрович", email ?? Slice1Scenario.UniqueEmail("portal"));
        var application = await s.Apply(s.Hr, vacancy, candidate, sendLetter: false);
        await s.MoveOk(s.Hr, application, "security_check", sendLetter: false);
        var card = await s.Hr.Read<JsonNode>(await s.Hr.Get($"/api/v1/recruiting/applications/{application}"));
        var address = card["candidate"]!["email"]!.GetValue<string>();
        var sent = await (west ? s.RecruiterWest : s.RecruiterEast).Post($"{Api}/applications/{application}/questionnaire/send");
        var status = await s.Hr.Read<JsonNode>(sent);
        var token = await LinkFor(address);
        return new Flow(s, application, candidate, address, status["id"]!.GetValue<Guid>(), token);
    }

    private async Task<string> LinkFor(string email)
    {
        await fx.Drain();
        await fx.SendAllEmails();
        string body;
        lock (fx.Email.Sent) body = fx.Email.Sent.Last(m => m.To == email && LinkRegex().IsMatch(m.Body)).Body;
        return LinkRegex().Match(body).Groups[1].Value;
    }

    private static Task<HttpResponseMessage> PostOtp(HttpClient http, string token) =>
        http.PostAsJsonAsync($"{Pub}/otp", new { token });

    private static Task<HttpResponseMessage> PostSession(HttpClient http, string token, string code) =>
        http.PostAsJsonAsync($"{Pub}/session", new { token, code });

    private async Task<string> RequestCode(HttpClient http, Flow f, string? token = null)
    {
        var before = EmailCount(f.Email);
        (await PostOtp(http, token ?? f.Token)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await fx.Drain();
        await fx.SendAllEmails();
        lock (fx.Email.Sent)
        {
            EmailCount(f.Email).ShouldBe(before + 1);
            return CodeRegex().Match(fx.Email.Sent.Last(m => m.To == f.Email).Body).Groups[1].Value;
        }
    }

    private int EmailCount(string email)
    {
        lock (fx.Email.Sent) return fx.Email.Sent.Count(m => m.To == email);
    }

    private async Task<HttpClient> Login(Flow f)
    {
        var http = fx.PublicFactory.CreateClient();
        var code = await RequestCode(http, f);
        var response = await PostSession(http, f.Token, code);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return http;
    }

    private static async Task<HttpResponseMessage> Save(HttpClient http, string section, object data) =>
        await http.PutAsJsonAsync($"{Pub}/sections/{section}", new { data });

    private static object Personal(string email, string taxId = TaxId) => new
    {
        last_name = "Кандидатенко", first_name = "Іван", middle_name = "Петрович", birth_date = BirthDate,
        birth_place = "Київ", gender = "male", marital_status = "single", citizenship = "Україна",
        registration_address = "м. Київ, вул. Вигадана, 1, кв. 2", residence_address = "м. Київ, вул. Вигадана, 1, кв. 2",
        criminal_record = "no", phone_mobile = "+380501234567", email, passport_type = "id_card",
        passport_number = PassportNumber, passport_issued_by = "1234", passport_issued_on = "2020-01-01", tax_id = taxId
    };

    private static async Task Upload(HttpClient http, string kind)
    {
        using var content = new MultipartFormDataContent();
        var part = new ByteArrayContent(Slice1Scenario.Pdf(kind));
        part.Headers.ContentType = new("application/pdf");
        content.Add(part, "file", $"{kind}.pdf");
        var response = await http.PostAsync($"{Pub}/documents?kind={kind}", content);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
    }

    /// <summary>Розділ V за версією шаблону: з v3 — обов'язкові ознайомлення (§17).</summary>
    private static object Consent(int version, bool? hasBenefits = null, string? benefits = null) => version >= 3
        ? new { personal_data_consent = true, accuracy_confirmed = true, has_benefits = hasBenefits, benefits, ack_personal_data = true,
            ack_internal_rules = true, signature_name = "Кандидатенко І. П." }
        : new { personal_data_consent = true, accuracy_confirmed = true, signature_name = "Кандидатенко І. П." };

    private async Task FillAndSubmit(HttpClient http, Flow f, string taxId = TaxId, string? criminalDetails = null, int version = 3)
    {
        (await Save(http, "header", new { vacancy = "Менеджер з продажу" })).EnsureSuccessStatusCode();
        (await Save(http, "personal", criminalDetails is null ? Personal(f.Email, taxId) : WithCriminalRecord(Personal(f.Email, taxId), criminalDetails)))
            .EnsureSuccessStatusCode();
        (await Save(http, "education", new
        {
            education = new[] { new { institution = "КНУ", city = "Київ", specialty = "Економіка", study_form = "full_time", started_on = "2008-09-01" } }
        })).EnsureSuccessStatusCode();
        (await Save(http, "family", new
        {
            family = new[] { new { relation = "spouse", full_name = "Кандидатенко Марія", birth_date = "1992-02-02", tax_id = TaxId } },
            verification_consent = true
        })).EnsureSuccessStatusCode();
        (await Save(http, "consent", Consent(version))).EnsureSuccessStatusCode();
        await Upload(http, "id_card");
        await Upload(http, "tax_id");
        var submit = await http.PostAsync($"{Pub}/submit", null);
        submit.StatusCode.ShouldBe(HttpStatusCode.OK, await submit.Content.ReadAsStringAsync());
    }

    private async Task SetToggle(string key, bool enabled)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SettingsDbContext>();
        (await db.FeatureToggles.FirstAsync(t => t.Key == key)).SetEnabled(enabled);
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Template_is_public_and_versioned()
    {
        var http = fx.PublicFactory.CreateClient();
        var template = JsonNode.Parse(await (await http.GetAsync($"{Pub}/template")).Content.ReadAsStringAsync())!;
        template["version"]!.GetValue<int>().ShouldBe(3);
        template["sections"]!.AsArray().Select(x => x!["id"]!.GetValue<string>()).ShouldContain("family");
    }

    [Fact]
    public async Task Public_host_serves_only_the_questionnaire_api_and_health()
    {
        var http = fx.PublicFactory.CreateClient();
        (await http.GetAsync("/health")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await http.GetAsync("/api/v1/portal/questionnaires")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await http.GetAsync("/api/v1/recruiting/candidates")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await http.GetAsync(Pub)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Full_candidate_flow_then_hr_verifies_exports_and_marks_transferred()
    {
        var f = await Start();
        var http = await Login(f);

        var opened = await f.S.Hr.Read<JsonNode>(await f.S.Hr.Get($"{Api}/applications/{f.Application}/questionnaire"));
        opened["status"]!.GetValue<string>().ShouldBe("opened");

        // Відоме з вакансії й картки кандидата вже підставлено.
        var form = JsonNode.Parse(await (await http.GetAsync(Pub)).Content.ReadAsStringAsync())!["data"]!;
        form["header"]!["enterprise"]!.GetValue<string>().ShouldNotBeNullOrWhiteSpace();
        form["header"]!["manager_name"]!.GetValue<string>().ShouldNotBeNullOrWhiteSpace();
        form["personal"]!["email"]!.GetValue<string>().ShouldBe(f.Email);

        await FillAndSubmit(http, f);
        var submitted = await f.S.Hr.Read<JsonNode>(await f.S.Hr.Get($"{Api}/applications/{f.Application}/questionnaire"));
        submitted["status"]!.GetValue<string>().ShouldBe("submitted");

        // Після подання кандидат не редагує.
        (await Save(http, "header", new { vacancy = "Інша" })).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        var full = await f.S.Hr.Read<JsonNode>(await f.S.Hr.Get($"{Api}/questionnaires/{f.Questionnaire}"));
        full["data"]!["personal"]!["tax_id"]!.GetValue<string>().ShouldBe(TaxId);
        full["data"]!["personal"]!["birth_date"]!.GetValue<string>().ShouldBe(BirthDate);
        full["documents"]!.AsArray().Count.ShouldBe(2);
        // Розділ IV кадровику без дозволу СБ не віддається й не виправляється.
        full["data"]!["family"].ShouldBeNull();
        full["securitySectionIncluded"]!.GetValue<bool>().ShouldBeFalse();
        full.ToJsonString().ShouldNotContain("Кандидатенко Марія");
        var correctFamily = await f.S.Hr.Put($"{Api}/questionnaires/{f.Questionnaire}/sections/family",
            new { data = new { family = Array.Empty<object>(), verification_consent = true } });
        correctFamily.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Експорт лише з перевіреної анкети.
        (await f.S.Hr.Get($"{Api}/questionnaires/{f.Questionnaire}/export?format=xlsx")).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        var corrected = await f.S.Hr.Put($"{Api}/questionnaires/{f.Questionnaire}/sections/personal",
            new { data = Personal(f.Email) });
        corrected.EnsureSuccessStatusCode();
        var verifyBody = await f.S.Hr.Read<JsonNode>(await f.S.Hr.Post($"{Api}/questionnaires/{f.Questionnaire}/verify"));
        verifyBody["status"]!.GetValue<string>().ShouldBe("verified");

        var xlsx = await f.S.Hr.Get($"{Api}/questionnaires/{f.Questionnaire}/export?format=xlsx");
        xlsx.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await xlsx.Content.ReadAsByteArrayAsync()).Length.ShouldBeGreaterThan(1000);
        var json = await f.S.Hr.Get($"{Api}/questionnaires/{f.Questionnaire}/export?format=json");
        json.StatusCode.ShouldBe(HttpStatusCode.OK);
        var jsonText = await json.Content.ReadAsStringAsync();
        jsonText.ShouldContain(TaxId);
        // Розділ IV (родина: ПІБ, РНОКПП, дати народження, адреси родичів) у пакет для 1С не йде.
        jsonText.ShouldNotContain("Кандидатенко Марія");
        jsonText.ShouldNotContain("1992-02-02");
        JsonNode.Parse(jsonText)!["family"].ShouldBeNull();
        using (var book = new ClosedXML.Excel.XLWorkbook(new MemoryStream(await (await f.S.Hr.Get($"{Api}/questionnaires/{f.Questionnaire}/export?format=xlsx")).Content.ReadAsByteArrayAsync())))
        {
            book.Worksheets.Select(w => w.Name).ShouldNotContain("Склад сім'ї");
            book.Worksheets.SelectMany(w => w.CellsUsed()).Select(c => c.GetString()).ShouldNotContain("Кандидатенко Марія");
        }

        var transferred = await f.S.Hr.Read<JsonNode>(await f.S.Hr.Post($"{Api}/questionnaires/{f.Questionnaire}/transferred"));
        transferred["status"]!.GetValue<string>().ShouldBe("transferred_1c");

        // Перегляд і експорт лишають слід у журналі доступу.
        (await Count($"audit.access_log where entity_id = '{f.Questionnaire}' and action = 'view'")).ShouldBeGreaterThanOrEqualTo(1);
        (await Count($"audit.access_log where entity_id = '{f.Questionnaire}' and action = 'export'")).ShouldBe(3);
    }

    [Fact]
    public async Task Protected_fields_are_ciphertext_in_the_database_and_absent_from_audit_logs_and_the_email_queue()
    {
        var f = await Start();
        var http = fx.PublicFactory.CreateClient();
        var code = await RequestCode(http, f);
        (await PostSession(http, f.Token, code)).StatusCode.ShouldBe(HttpStatusCode.OK);
        await FillAndSubmit(http, f);

        var raw = await fx.Sql<string>($"select data::text as \"Value\" from portal.questionnaire where id = '{f.Questionnaire}'");
        raw.ShouldNotContain(TaxId);
        raw.ShouldNotContain(PassportNumber);
        raw.ShouldNotContain(BirthDate);
        raw.ShouldNotContain("Вигадана");
        raw.ShouldContain("Кандидатенко"); // незахищені поля лишаються читабельними

        var audit = await fx.Sql<string>(
            $"select coalesce(string_agg(changes::text, ' '), '') as \"Value\" from audit.change_log where entity_id = '{f.Questionnaire}'");
        audit.ShouldNotContain(TaxId);
        audit.ShouldNotContain(PassportNumber);
        audit.ShouldNotContain("Вигадана");

        // Черга листів після відправлення: ні токена посилання, ні коду (тіло з секретом шифрується й стирається).
        var queue = await fx.Sql<string>(
            $"select coalesce(string_agg(subject || ' ' || body, ' '), '') as \"Value\" from notify.email_outbox where to_email = '{f.Email}'");
        queue.ShouldNotContain(f.Token);
        queue.ShouldNotContain(code);
        (await Count($"notify.email_outbox where to_email = '{f.Email}' and body_protected")).ShouldBe(2);
        (await Count($"notify.email_outbox where to_email = '{f.Email}' and body_protected and body <> ''")).ShouldBe(0);
        // Секрет у portal.outgoing_email після постановки в чергу обнулено.
        (await Count($"portal.outgoing_email where secret_protected is not null and form_link_id in (select id from portal.form_link where questionnaire_id = '{f.Questionnaire}')")).ShouldBe(0);

        // Журнали хостів (Hrm.Web/Worker і Hrm.Public): без токена, коду й захищених полів.
        var log = fx.Log.Text();
        log.ShouldContain("Міграції"); // приймач справді підключений до журналу хостів
        log.ShouldNotContain(f.Token);
        Regex.IsMatch(log, $@"\b{code}\b").ShouldBeFalse();
        log.ShouldNotContain(TaxId);
        log.ShouldNotContain(PassportNumber);
        log.ShouldNotContain("Вигадана");
    }

    [Fact]
    public async Task Link_token_goes_in_the_fragment_and_the_request_body_never_in_a_path()
    {
        var f = await Start();
        string body;
        lock (fx.Email.Sent) body = fx.Email.Sent.Last(m => m.To == f.Email && LinkRegex().IsMatch(m.Body)).Body;
        body.ShouldContain($"{HrmFixture.PublicBaseUrl}/q#{f.Token}");
        body.ShouldNotContain($"/q/{f.Token}");

        var response = await PostOtp(fx.PublicFactory.CreateClient(), f.Token);
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        response.RequestMessage!.RequestUri!.ToString().ShouldNotContain(f.Token);
    }

    [Fact]
    public async Task Unknown_expired_and_revoked_links_answer_identically()
    {
        var f = await Start();
        var http = fx.PublicFactory.CreateClient();

        var unknown = await PostOtp(http, PortalTokenSample());

        // Прострочене.
        await fx.Exec($"update portal.form_link set expires_at = now() - interval '1 minute' where questionnaire_id = '{f.Questionnaire}'");
        var expired = await PostOtp(http, f.Token);

        // Відкликане повторним надсиланням: старий токен мертвий, новий живий.
        await fx.Exec($"update portal.form_link set expires_at = now() + interval '7 days' where questionnaire_id = '{f.Questionnaire}'");
        (await f.S.RecruiterEast.Post($"{Api}/applications/{f.Application}/questionnaire/send")).EnsureSuccessStatusCode();
        var newToken = await LinkFor(f.Email);
        newToken.ShouldNotBe(f.Token);
        var revoked = await PostOtp(http, f.Token);

        var garbage = await PostOtp(http, "abc");

        foreach (var r in new[] { unknown, expired, revoked, garbage }) r.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var bodies = new[] { unknown, expired, revoked, garbage }.Select(r => Regex.Replace(r.Content.ReadAsStringAsync().Result, "\"traceId\":\"[^\"]*\"", "")).ToList();
        bodies.Distinct().Count().ShouldBe(1, string.Join(" | ", bodies));
        (await PostOtp(http, newToken)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task After_a_merge_the_link_goes_to_the_main_candidate()
    {
        var f = await Start();
        var mainEmail = Slice1Scenario.UniqueEmail("main");
        var main = await f.S.NewCandidate(f.S.Hr, "Основненко Вигаданий", mainEmail);
        (await f.S.Hr.Post($"/api/v1/recruiting/candidates/{main}/merge", new { sourceId = f.Candidate })).EnsureSuccessStatusCode();
        var before = EmailCount(f.Email);
        (await f.S.RecruiterEast.Post($"{Api}/applications/{f.Application}/questionnaire/send")).EnsureSuccessStatusCode();
        (await LinkFor(mainEmail)).ShouldNotBe(f.Token);
        EmailCount(f.Email).ShouldBe(before);
    }

    private static string PortalTokenSample() => Convert.ToBase64String(new byte[32].Select((_, i) => (byte)(i * 7 + 3)).ToArray())
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    [Fact]
    public async Task Otp_locks_after_five_wrong_attempts_and_a_new_code_is_limited_per_hour()
    {
        var f = await Start();
        var http = fx.PublicFactory.CreateClient();
        var code = await RequestCode(http, f);
        var wrong = code == "000000" ? "111111" : "000000";
        HttpResponseMessage last = null!;
        for (var i = 0; i < 5; i++) last = await PostSession(http, f.Token, wrong);
        last.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        (await last.Code()).ShouldBe("otp_locked");
        // Навіть правильний код після блокування не діє.
        (await PostSession(http, f.Token, code)).StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        (await http.GetAsync(Pub)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        // Новий код скидає блокування, але запитів не більше п'яти на годину.
        for (var i = 0; i < 4; i++) (await PostOtp(http, f.Token)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var limited = await PostOtp(http, f.Token);
        limited.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        (await limited.Code()).ShouldBe("otp_rate_limited");
    }

    [Fact]
    public async Task Expired_code_is_rejected()
    {
        var f = await Start();
        var http = fx.PublicFactory.CreateClient();
        var code = await RequestCode(http, f);
        await fx.Exec($"update portal.otp set expires_at = now() - interval '1 minute' where form_link_id in (select id from portal.form_link where questionnaire_id = '{f.Questionnaire}')");
        var response = await PostSession(http, f.Token, code);
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await response.Code()).ShouldBe("otp_invalid");
    }

    [Fact]
    public async Task Draft_autosave_survives_a_new_session_and_submit_validates_everything()
    {
        var f = await Start();
        var http = await Login(f);
        (await Save(http, "personal", new { last_name = "Кандидатенко", tax_id = "1234567890" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest); // хибна контрольна цифра
        (await Save(http, "personal", new { last_name = "Кандидатенко", birth_date = BirthDate })).EnsureSuccessStatusCode();

        // Неповна анкета не подається.
        var submit = await http.PostAsync($"{Pub}/submit", null);
        submit.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // Новий вхід: чернетка на місці, поля розшифровані.
        var again = await Login(f);
        var view = JsonNode.Parse(await (await again.GetAsync(Pub)).Content.ReadAsStringAsync())!;
        view["editable"]!.GetValue<bool>().ShouldBeTrue();
        view["data"]!["personal"]!["birth_date"]!.GetValue<string>().ShouldBe(BirthDate);
    }

    [Fact]
    public async Task Recruiter_sees_status_only_security_sees_section_four_and_hr_sees_it_only_with_the_security_permission()
    {
        var f = await Start();
        var http = await Login(f);
        await FillAndSubmit(http, f);

        var recruiter = f.S.RecruiterEast;
        // Область рекрутера — Схід; вакансія в Сході.
        (await recruiter.Get($"{Api}/applications/{f.Application}/questionnaire")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await recruiter.Get($"{Api}/questionnaires/{f.Questionnaire}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await recruiter.Get($"{Api}/questionnaires/{f.Questionnaire}/security")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await recruiter.Get($"{Api}/questionnaires/{f.Questionnaire}/export?format=json")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        // Чужий (Захід) рекрутер навіть статус не бачить.
        (await f.S.RecruiterWest.Get($"{Api}/applications/{f.Application}/questionnaire")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var manager = f.S.Manager;
        (await manager.Get($"{Api}/questionnaires/{f.Questionnaire}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var security = fx.ClientFor(await fx.CreateUser("security", ScopeKind.All, null));
        (await security.Get($"{Api}/questionnaires/{f.Questionnaire}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var section = await security.Read<JsonNode>(await security.Get($"{Api}/questionnaires/{f.Questionnaire}/security"));
        section["sectionId"]!.GetValue<string>().ShouldBe("family");
        section["data"]!["family"]![0]!["full_name"]!.GetValue<string>().ShouldBe("Кандидатенко Марія");
        section["data"]!["family"]![0]!["birth_date"]!.GetValue<string>().ShouldBe("1992-02-02");
        section["data"]!.ToJsonString().ShouldNotContain(PassportNumber);
        section["documents"]!.AsArray().Count.ShouldBe(2);
        section["applicationId"]!.GetValue<Guid>().ShouldBe(f.Application);

        // Список для СБ (без змісту) і шаблон для відображення; рекрутеру й кадровий список СБ недоступні.
        var queue = await security.Read<JsonNode>(await security.Get($"{Api}/security/questionnaires"));
        queue.AsArray().Any(q => q!["id"]!.GetValue<Guid>() == f.Questionnaire).ShouldBeTrue();
        (await security.Get($"{Api}/security/template")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await security.Get($"{Api}/questionnaires")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await recruiter.Get($"{Api}/security/questionnaires")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await f.S.Hr.Get($"{Api}/questionnaires/template")).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Кадровик бачить розділ IV лише з дозволом служби безпеки.
        (await f.S.Hr.Read<JsonNode>(await f.S.Hr.Get($"{Api}/questionnaires/{f.Questionnaire}")))["data"]!["family"].ShouldBeNull();
        var hrSecurityUser = await fx.CreateUser("hr_admin", ScopeKind.All, null);
        await fx.Grant(hrSecurityUser, "security", ScopeKind.All, null);
        var hrSecurity = fx.ClientFor(hrSecurityUser);
        var withFamily = await hrSecurity.Read<JsonNode>(await hrSecurity.Get($"{Api}/questionnaires/{f.Questionnaire}"));
        withFamily["securitySectionIncluded"]!.GetValue<bool>().ShouldBeTrue();
        withFamily["data"]!["family"]!["family"]![0]!["full_name"]!.GetValue<string>().ShouldBe("Кандидатенко Марія");

        // Документ відкривається службі безпеки через Files, рекрутеру — ні.
        var fileId = section["documents"]![0]!["fileId"]!.GetValue<Guid>();
        (await security.Get($"/api/v1/files/{fileId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await recruiter.Get($"/api/v1/files/{fileId}")).StatusCode.ShouldNotBe(HttpStatusCode.OK);
        (await Count($"audit.access_log where entity_id = '{f.Questionnaire}' and action = 'view'")).ShouldBeGreaterThanOrEqualTo(1);
    }

    [Fact]
    public async Task Security_records_a_conclusion_and_the_hiring_card_shows_questionnaire_status()
    {
        var f = await Start();
        var security = fx.ClientFor(await fx.CreateUser("security", ScopeKind.All, null));
        var created = await security.Post($"/api/v1/recruiting/applications/{f.Application}/security-check",
            new { conclusion = "conditional", comment = "Потрібне уточнення (тест)" });
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        // Рекрутер висновок не пише.
        (await f.S.RecruiterEast.Post($"/api/v1/recruiting/applications/{f.Application}/security-check", new { conclusion = "recommended" }))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var card = await f.S.RecruiterEast.Read<JsonNode>(await f.S.RecruiterEast.Get($"/api/v1/recruiting/applications/{f.Application}"));
        card["securityConclusion"]!["conclusion"]!.GetValue<string>().ShouldBe("conditional");
        card["questionnaire"]!["status"]!.GetValue<string>().ShouldBe("sent");
        (await Count($"recruit.security_check where application_id = '{f.Application}'")).ShouldBe(1);
    }

    [Fact]
    public async Task Entering_security_check_stage_creates_and_emails_the_questionnaire_when_auto_send_is_on()
    {
        await SetToggle("portal.auto-send", true);
        try
        {
            var s = await Slice1Scenario.Create(fx);
            var vacancy = await s.OpenVacancy();
            var email = Slice1Scenario.UniqueEmail("auto");
            var candidate = await s.NewCandidate(s.Hr, "Автоматичний Кандидат", email);
            var application = await s.Apply(s.Hr, vacancy, candidate, sendLetter: false);
            await s.MoveOk(s.Hr, application, "security_check", sendLetter: false);
            var token = await LinkFor(email);
            token.Length.ShouldBe(43);
            var status = await s.Hr.Read<JsonNode>(await s.Hr.Get($"{Api}/applications/{application}/questionnaire"));
            status["status"]!.GetValue<string>().ShouldBe("sent");

            // Повторний перехід не створює другу анкету.
            await s.MoveOk(s.Hr, application, "psych_check", sendLetter: false);
            await s.MoveOk(s.Hr, application, "security_check", sendLetter: false);
            await fx.Drain();
            (await Count($"portal.questionnaire where application_id = '{application}'")).ShouldBe(1);
        }
        finally { await SetToggle("portal.auto-send", false); }
    }

    [Fact]
    public async Task Future_employee_is_created_once_when_hired_and_verified_in_either_order()
    {
        // Порядок 1: спершу перевірено, потім найнято.
        var a = await Start();
        await FillAndSubmit(await Login(a), a);
        (await a.S.Hr.Post($"{Api}/questionnaires/{a.Questionnaire}/verify")).EnsureSuccessStatusCode();
        (await Count($"org.person where source = 'hrm' and ext_ref = '{a.Questionnaire:N}'")).ShouldBe(0);
        await a.S.MoveOk(a.S.Hr, a.Application, "hired", sendLetter: false);
        await fx.Drain();
        (await Count($"org.person where source = 'hrm' and ext_ref = '{a.Questionnaire:N}'")).ShouldBe(1);
        await fx.Drain();
        (await Count($"org.person where source = 'hrm' and ext_ref = '{a.Questionnaire:N}'")).ShouldBe(1);

        // Порядок 2: спершу найнято, потім перевірено.
        var b = await Start();
        await FillAndSubmit(await Login(b), b, OtherTaxId);
        await b.S.MoveOk(b.S.Hr, b.Application, "hired", sendLetter: false);
        await fx.Drain();
        (await Count($"org.person where source = 'hrm' and ext_ref = '{b.Questionnaire:N}'")).ShouldBe(0);
        (await b.S.Hr.Post($"{Api}/questionnaires/{b.Questionnaire}/verify")).EnsureSuccessStatusCode();
        // Повторні події й повторна перевірка нічого не дублюють.
        (await b.S.Hr.Post($"{Api}/questionnaires/{b.Questionnaire}/verify")).StatusCode.ShouldNotBe(HttpStatusCode.InternalServerError);
        await fx.Drain();
        (await Count($"org.person where source = 'hrm' and ext_ref = '{b.Questionnaire:N}'")).ShouldBe(1);

        // В Org немає відкритого РНОКПП: лише blind index.
        var hash = await fx.Sql<string>($"select tax_id_hash as \"Value\" from org.person where source = 'hrm' and ext_ref = '{b.Questionnaire:N}'");
        hash.ShouldNotBeNullOrEmpty();
        hash.ShouldNotContain(TaxId);
        (await Count($"org.person where source = 'hrm' and ext_ref = '{b.Questionnaire:N}' and tax_id is null")).ShouldBe(1);
    }

    [Fact]
    public async Task Retention_purges_only_applications_closed_longer_than_the_term_and_never_active_or_hired_ones()
    {
        var closed = await Start();
        await FillAndSubmit(await Login(closed), closed);
        var recentlyClosed = await Start();
        var active = await Start();
        await FillAndSubmit(await Login(active), active);
        var hired = await Start();
        await FillAndSubmit(await Login(hired), hired);
        await closed.S.MoveOk(closed.S.Hr, closed.Application, "rejected", sendLetter: false, rejectReason: "Не підійшов (тест)");
        await recentlyClosed.S.MoveOk(recentlyClosed.S.Hr, recentlyClosed.Application, "rejected", sendLetter: false, rejectReason: "Не підійшов (тест)");
        await hired.S.MoveOk(hired.S.Hr, hired.Application, "hired", sendLetter: false);
        await fx.Drain();
        (await Count($"portal.questionnaire where id = '{closed.Questionnaire}' and closed_at is not null")).ShouldBe(1);
        (await Count($"portal.questionnaire where id = '{active.Questionnaire}' and closed_at is null")).ShouldBe(1);
        var keys = new List<string>();
        foreach (var key in await StorageKeys(closed.Questionnaire)) keys.Add(key);
        keys.Count.ShouldBe(2);
        foreach (var key in keys) File.Exists(Path.Combine(fx.FilesRoot, key)).ShouldBeTrue(key);
        (await Count($"notify.email_outbox where to_email = '{closed.Email}'")).ShouldBeGreaterThan(0);

        // Усі анкети давні, але відлік строку — від закриття заявки: давно закрита лише перша.
        var all = $"'{closed.Questionnaire}', '{recentlyClosed.Questionnaire}', '{active.Questionnaire}', '{hired.Questionnaire}'";
        await fx.Exec($"update portal.questionnaire set created_at = now() - interval '400 days' where id in ({all})");
        await fx.Exec($"update portal.questionnaire set closed_at = now() - interval '200 days' where id = '{closed.Questionnaire}'");
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
            (await scope.ServiceProvider.GetRequiredService<IPortalJobs>().PurgeExpired()).ShouldBeGreaterThanOrEqualTo(1);

        (await Count($"portal.questionnaire where id = '{closed.Questionnaire}' and purged_at is not null")).ShouldBe(1);
        (await fx.Sql<string>($"select data::text as \"Value\" from portal.questionnaire where id = '{closed.Questionnaire}'")).ShouldNotContain("Кандидатенко");
        (await Count($"files.file where owner_id = '{closed.Questionnaire}'")).ShouldBe(0);
        // Вміст файлів фізично видалено зі сховища, не лише метадані.
        foreach (var key in keys) File.Exists(Path.Combine(fx.FilesRoot, key)).ShouldBeFalse(key);
        (await Count($"portal.questionnaire_document where questionnaire_id = '{closed.Questionnaire}'")).ShouldBe(0);
        (await Count($"portal.session where questionnaire_id = '{closed.Questionnaire}'")).ShouldBe(0);
        // Листи з посиланням і кодом (адреса, ПІБ) прибрано з черги Notifications.
        (await Count($"notify.email_outbox where to_email = '{closed.Email}' and dedupe_key like 'portal.%'")).ShouldBe(0);
        (await PostOtp(fx.PublicFactory.CreateClient(), closed.Token)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        foreach (var kept in new[] { recentlyClosed, active, hired })
            (await Count($"portal.questionnaire where id = '{kept.Questionnaire}' and purged_at is null")).ShouldBe(1, kept.Questionnaire.ToString());
        (await Count($"files.file where owner_id = '{active.Questionnaire}'")).ShouldBe(2);
    }

    [Fact]
    public async Task Retention_never_purges_an_active_application_even_if_its_closure_date_was_set_wrongly()
    {
        var active = await Start();
        await FillAndSubmit(await Login(active), active);
        await fx.Exec($"update portal.questionnaire set created_at = now() - interval '400 days', closed_at = now() - interval '400 days' where id = '{active.Questionnaire}'");
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IPortalJobs>().PurgeExpired();
        (await Count($"portal.questionnaire where id = '{active.Questionnaire}' and purged_at is null")).ShouldBe(1);
        (await Count($"files.file where owner_id = '{active.Questionnaire}'")).ShouldBe(2);
    }

    private async Task<List<string>> StorageKeys(Guid questionnaire)
    {
        var joined = await fx.Sql<string>($"select coalesce(string_agg(storage_key, '|'), '') as \"Value\" from files.file where owner_id = '{questionnaire}'");
        return joined.Split('|', StringSplitOptions.RemoveEmptyEntries).ToList();
    }

    [Fact]
    public async Task Public_database_role_cannot_read_recruiting_or_org_data()
    {
        await using var connection = new NpgsqlConnection(fx.PublicConnectionString);
        await connection.OpenAsync();
        foreach (var table in new[] { "recruit.candidate", "recruit.application", "org.person", "org.department", "access.app_user", "audit.change_log" })
        {
            await using var command = new NpgsqlCommand($"select 1 from {table} limit 1", connection);
            var error = await Should.ThrowAsync<PostgresException>(async () => await command.ExecuteScalarAsync());
            error.SqlState.ShouldBe("42501", table);
        }
        await using var allowed = new NpgsqlCommand("select count(*) from portal.questionnaire", connection);
        (await allowed.ExecuteScalarAsync()).ShouldNotBeNull();
    }

    [Fact]
    public async Task Public_rate_limit_applies_per_ip_and_per_token()
    {
        await using var limited = fx.CreateAppFactory(new()
        {
            ["Public:RateLimit:IpPerMinute"] = "100000", ["Public:RateLimit:TokenPerMinute"] = "3"
        });
        var http = limited.CreateClient();
        var token = PortalTokenSample();
        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 6; i++) codes.Add((await PostOtp(http, token)).StatusCode);
        codes.Take(3).ShouldAllBe(c => c == HttpStatusCode.NotFound);
        codes.Skip(3).ShouldAllBe(c => c == HttpStatusCode.TooManyRequests);

        await using var ipLimited = fx.CreateAppFactory(new() { ["Public:RateLimit:IpPerMinute"] = "4" });
        var client = ipLimited.CreateClient();
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 8; i++) statuses.Add((await client.GetAsync($"{Pub}/template")).StatusCode);
        statuses.ShouldContain(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task Session_cookie_is_http_only_strict_and_scoped_to_public()
    {
        var f = await Start();
        var http = fx.PublicFactory.CreateClient();
        var code = await RequestCode(http, f);
        var response = await PostSession(http, f.Token, code);
        var cookie = response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("portal.session="));
        cookie.ShouldContain("httponly", Case.Insensitive);
        cookie.ShouldContain("samesite=strict", Case.Insensitive);
        cookie.ShouldContain("path=/public", Case.Insensitive);
        // Код одноразовий.
        (await PostSession(fx.PublicFactory.CreateClient(), f.Token, code)).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    private async Task<int> Count(string from) => await fx.Sql<int>($"select count(*)::int as \"Value\" from {from}");

    [Fact]
    public async Task Submitted_questionnaire_reaches_hr_and_security_with_the_name_only_in_their_queues()
    {
        var f = await Start();
        var hrUser = await fx.CreateUser("hr_admin", ScopeKind.Subtree, f.S.Org.East);
        var foreignHr = await fx.CreateUser("hr_admin", ScopeKind.Subtree, f.S.Org.West);
        var securityUser = await fx.CreateUser("security", ScopeKind.All, null);
        var (hr, security) = (fx.ClientFor(hrUser), fx.ClientFor(securityUser));
        async Task<JsonNode?> Action(ApiClient client) => (await client.GetJson("/api/v1/manager/inbox?limit=200"))["items"]!.AsArray()
            .SingleOrDefault(i => i!["key"]!.GetValue<string>() == $"portal.questionnaire-verify:{f.Questionnaire}");
        (await Action(hr)).ShouldBeNull();

        await FillAndSubmit(await Login(f), f);
        await fx.Drain();
        async Task<string> Links(Guid user) => await fx.Sql<string>(
            $"select coalesce(string_agg(link, ' '), '') as \"Value\" from notify.inbox_item where user_id = '{user}' and dedupe_key like 'portal.questionnaire-%{f.Questionnaire}'");
        (await Links(hrUser.Id)).ShouldBe($"/portal/questionnaires/{f.Questionnaire}");
        (await Links(securityUser.Id)).ShouldBe($"/security/questionnaires/{f.Questionnaire}");
        (await Links(foreignHr.Id)).ShouldBe("");
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from notify.inbox_item where dedupe_key like 'portal.questionnaire-%{f.Questionnaire}' and (title || body) like '%Кандидатенко%'")).ShouldBe(0);

        var action = (await Action(hr))!;
        action["link"]!.GetValue<string>().ShouldBe($"/portal/questionnaires/{f.Questionnaire}");
        action["personName"]!.GetValue<string>().ShouldBe("Кандидатенко Іван Петрович");
        (await Action(fx.ClientFor(foreignHr))).ShouldBeNull();
        (await Action(f.S.RecruiterEast)).ShouldBeNull();

        string? Name(JsonNode list) => list.AsArray().Single(q => q!["id"]!.GetValue<Guid>() == f.Questionnaire)!["candidateName"]?.GetValue<string>();
        Name(await hr.GetJson($"{Api}/questionnaires?status=submitted&limit=100")).ShouldBe("Кандидатенко Іван Петрович");
        Name(await security.GetJson($"{Api}/security/questionnaires?status=submitted&limit=100")).ShouldBe("Кандидатенко Іван Петрович");

        // Перевірили — черга порожня, рекрутер знає.
        (await hr.Post($"{Api}/questionnaires/{f.Questionnaire}/verify")).EnsureSuccessStatusCode();
        await fx.Drain();
        (await Action(hr)).ShouldBeNull();
        (await Count($"notify.inbox_item where dedupe_key = 'portal.questionnaire-verified:{f.Questionnaire}' and link = '/recruiting/applications/{f.Application}'")).ShouldBe(1);
    }

    [Fact]
    public async Task Auto_send_skips_a_candidate_without_email_instead_of_showing_sent()
    {
        await SetToggle("portal.auto-send", true);
        try
        {
            var s = await Slice1Scenario.Create(fx);
            var candidate = await s.NewCandidate(s.Hr, "Безадресний Кандидат");
            await fx.Exec($"update recruit.candidate set email = null where id = '{candidate}'");
            var application = await s.Apply(s.Hr, await s.OpenVacancy(), candidate, sendLetter: false);
            await s.MoveOk(s.Hr, application, "security_check", sendLetter: false);
            await fx.Drain();
            (await Count($"portal.questionnaire where application_id = '{application}'")).ShouldBe(0);
        }
        finally { await SetToggle("portal.auto-send", false); }
    }
}

internal static class PublicFactoryExtensions
{
    public static WebApplicationFactory<publichost::Program> CreateAppFactory(this HrmFixture fx, Dictionary<string, string?> settings) =>
        fx.CreatePublicFactory(settings);
}
