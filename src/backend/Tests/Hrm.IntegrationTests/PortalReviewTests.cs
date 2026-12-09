extern alias publichost;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Azure.Security.KeyVault.Secrets;
using Hrm.Modules.CandidatePortal.Domain;
using Hrm.Modules.Notifications.Domain;
using Hrm.Modules.Notifications.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Hrm.Platform.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using PublicHost = publichost::Hrm.Public.PublicHost;

namespace Hrm.IntegrationTests;

/// <summary>Виправлення за рев'ю зрізу 2: доступ до розділу IV, роль hrm_public, найм після анкети, конфлікт РНОКПП, ліміти.</summary>
public sealed partial class PortalTests
{
    private static readonly Random TaxRng = new();

    /// <summary>Випадковий РНОКПП із вірною контрольною цифрою: тести ділять одну БД, а blind index в Org унікальний.</summary>
    private static string NewTaxId()
    {
        while (true)
        {
            var head = string.Concat(Enumerable.Range(0, 9).Select(_ => TaxRng.Next(0, 10)));
            for (var d = 0; d < 10; d++)
                if (FieldFormats.IsTaxId(head + d)) return head + d;
        }
    }

    [Fact]
    public async Task Questionnaire_sent_after_hire_registers_the_hire_and_the_future_employee_on_verify()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var email = Slice1Scenario.UniqueEmail("late");
        var candidate = await s.NewCandidate(s.Hr, "Пізній Кандидат", email);
        var application = await s.Apply(s.Hr, vacancy, candidate, sendLetter: false);
        await s.MoveOk(s.Hr, application, "hired", sendLetter: false);
        await fx.Drain();

        var status = await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Post($"{Api}/applications/{application}/questionnaire/send"));
        var questionnaire = status["id"]!.GetValue<Guid>();
        (await Count($"portal.questionnaire where id = '{questionnaire}' and hired_at is not null")).ShouldBe(1);

        var f = new Flow(s, application, candidate, email, questionnaire, await LinkFor(email));
        await FillAndSubmit(await Login(f), f, NewTaxId());
        (await s.Hr.Post($"{Api}/questionnaires/{questionnaire}/verify")).EnsureSuccessStatusCode();
        (await Count($"org.person where source = 'hrm' and ext_ref = '{questionnaire:N}'")).ShouldBe(1);
    }

    [Fact]
    public async Task Tax_id_already_owned_by_another_person_is_flagged_for_hr_instead_of_linked()
    {
        var taxId = NewTaxId();
        var first = await Start();
        await FillAndSubmit(await Login(first), first, taxId);
        (await first.S.Hr.Post($"{Api}/questionnaires/{first.Questionnaire}/verify")).EnsureSuccessStatusCode();
        await first.S.MoveOk(first.S.Hr, first.Application, "hired", sendLetter: false);

        var second = await Start();
        await FillAndSubmit(await Login(second), second, taxId);
        (await second.S.Hr.Post($"{Api}/questionnaires/{second.Questionnaire}/verify")).EnsureSuccessStatusCode();
        await second.S.MoveOk(second.S.Hr, second.Application, "hired", sendLetter: false);
        await fx.Drain();

        (await Count($"org.person where source = 'hrm' and ext_ref = '{first.Questionnaire:N}'")).ShouldBe(1);
        // Друга анкета не прив'язана до чужої особи й не створила дубль: кадровик бачить попередження.
        (await Count($"org.person where source = 'hrm' and ext_ref = '{second.Questionnaire:N}'")).ShouldBe(0);
        var view = await second.S.Hr.Read<JsonNode>(await second.S.Hr.Get($"{Api}/questionnaires/{second.Questionnaire}"));
        view["futurePersonConflict"]!.GetValue<bool>().ShouldBeTrue();
        view["futurePersonId"].ShouldBeNull();
        var firstView = await first.S.Hr.Read<JsonNode>(await first.S.Hr.Get($"{Api}/questionnaires/{first.Questionnaire}"));
        firstView["futurePersonConflict"]!.GetValue<bool>().ShouldBeFalse();
        firstView["futurePersonId"].ShouldNotBeNull();
    }

    [Fact]
    public async Task Rejecting_the_application_revokes_links_and_closes_candidate_sessions()
    {
        var f = await Start();
        var http = await Login(f);
        (await http.GetAsync(Pub)).StatusCode.ShouldBe(HttpStatusCode.OK);

        await f.S.MoveOk(f.S.Hr, f.Application, "rejected", sendLetter: false, rejectReason: "Не підійшов (тест)");
        await fx.Drain();

        (await http.GetAsync(Pub)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await PostOtp(fx.PublicFactory.CreateClient(), f.Token)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Count($"portal.form_link where questionnaire_id = '{f.Questionnaire}' and revoked_at is null")).ShouldBe(0);
        (await Count($"portal.questionnaire where id = '{f.Questionnaire}' and closed_at is not null")).ShouldBe(1);
        // Закриту заявку повторно надіслати не можна.
        (await f.S.RecruiterEast.Post($"{Api}/applications/{f.Application}/questionnaire/send")).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Twenty_wrong_codes_over_the_link_lifetime_revoke_the_link()
    {
        var f = await Start();
        var http = fx.PublicFactory.CreateClient();
        HttpResponseMessage last = null!;
        for (var round = 0; round < FormLink.MaxFailedOtpAttempts / Otp.MaxAttempts; round++)
        {
            var code = await RequestCode(http, f);
            var wrong = code == "000000" ? "111111" : "000000";
            for (var i = 0; i < Otp.MaxAttempts; i++) last = await PostSession(http, f.Token, wrong);
        }
        last.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        (await last.Code()).ShouldBe("link_locked");
        (await PostOtp(http, f.Token)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Рекрутер надсилає нове посилання — воно працює.
        (await f.S.RecruiterEast.Post($"{Api}/applications/{f.Application}/questionnaire/send")).EnsureSuccessStatusCode();
        (await PostOtp(http, await LinkFor(f.Email))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Public_role_sees_only_candidate_portal_files_and_not_the_migration_history()
    {
        var foreign = Guid.NewGuid();
        await fx.Exec($"insert into files.file (id, owner_module, owner_type, owner_id, name, content_type, size, sha256, storage_key, scan_status, created_at) values ('{foreign}', 'Recruiting', 'candidate', gen_random_uuid(), 'cv.pdf', 'application/pdf', 1, 'x', 'recruiting/rls/{foreign:N}', 'clean', now())");

        await using var connection = new NpgsqlConnection(fx.PublicConnectionString);
        await connection.OpenAsync();
        async Task<object?> Scalar(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            return await command.ExecuteScalarAsync();
        }

        (await Scalar($"select count(*) from files.file where id = '{foreign}'")).ShouldBe(0L);
        (await Scalar("select count(*) from files.file where owner_module <> 'CandidatePortal'")).ShouldBe(0L);
        var insert = await Should.ThrowAsync<PostgresException>(() => Scalar(
            "insert into files.file (id, owner_module, owner_type, owner_id, name, content_type, size, sha256, storage_key, scan_status, created_at) " +
            "values (gen_random_uuid(), 'Recruiting', 'candidate', gen_random_uuid(), 'x.pdf', 'application/pdf', 1, 'x', 'recruiting/' || gen_random_uuid(), 'clean', now())"));
        insert.SqlState.ShouldBe("42501");
        // Чужий рядок для ролі невидимий: delete нічого не видаляє.
        await using (var delete = new NpgsqlCommand($"delete from files.file where id = '{foreign}'", connection))
            (await delete.ExecuteNonQueryAsync()).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from files.file where id = '{foreign}'")).ShouldBe(1);

        var history = await Should.ThrowAsync<PostgresException>(() => Scalar("select count(*) from portal.\"__ef_migrations_history\""));
        history.SqlState.ShouldBe("42501");
        foreach (var table in new[] { "notify.email_outbox", "platform.inbox_message", "files.\"__ef_migrations_history\"" })
            (await Should.ThrowAsync<PostgresException>(() => Scalar($"select 1 from {table} limit 1"))).SqlState.ShouldBe("42501", table);
    }

    [Fact]
    public async Task Public_role_grants_are_restored_by_every_migrator_run()
    {
        await fx.Exec("grant select on portal.\"__ef_migrations_history\" to hrm_public; revoke select on portal.questionnaire from hrm_public");
        await MigrationRunner.Run(fx.Factory.Services);

        await using var connection = new NpgsqlConnection(fx.PublicConnectionString);
        await connection.OpenAsync();
        await using (var allowed = new NpgsqlCommand("select count(*) from portal.questionnaire", connection))
            (await allowed.ExecuteScalarAsync()).ShouldNotBeNull();
        await using var history = new NpgsqlCommand("select count(*) from portal.\"__ef_migrations_history\"", connection);
        (await Should.ThrowAsync<PostgresException>(() => history.ExecuteScalarAsync())).SqlState.ShouldBe("42501");
    }

    [Theory]
    [InlineData("hrm--Encryption--FieldKey", false)]
    [InlineData("common--Smtp--Password", false)]
    [InlineData("hrm--ConnectionStrings--Hrm", false)]
    [InlineData("hrm-public--ConnectionStrings--HrmPublic", true)]
    [InlineData("hrm-public--Public--Files--S3--SecretKey", true)]
    public void Public_host_loads_only_its_own_key_vault_secrets(string secret, bool loaded)
    {
        var properties = SecretModelFactory.SecretProperties(name: secret);
        new HrmKeyVaultSecretManager(PublicHost.SecretPrefixes).Load(properties).ShouldBe(loaded);
        // Hrm.Web, Worker і Migrator навпаки: публічних секретів не читають.
        if (loaded) new HrmKeyVaultSecretManager().Load(properties).ShouldBeFalse();
    }

    [Fact]
    public void Public_host_uses_its_own_connection_and_s3_credentials_and_only_candidate_portal_files()
    {
        var config = new ConfigurationManager();
        config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Hrm"] = "Host=db;Username=hrm_web",
            ["ConnectionStrings:HrmPublic"] = "Host=db;Username=hrm_public",
            ["Files:S3:AccessKey"] = "web-key",
            ["Files:S3:SecretKey"] = "web-secret",
            ["Files:S3:Bucket"] = "hrm-files",
            ["Public:Files:S3:AccessKey"] = "public-key",
            ["Public:Files:S3:SecretKey"] = "public-secret"
        });
        PublicHost.Narrow(config);
        config.GetConnectionString("Hrm").ShouldBe("Host=db;Username=hrm_public");
        config["Files:S3:AccessKey"].ShouldBe("public-key");
        config["Files:S3:SecretKey"].ShouldBe("public-secret");
        config["Files:S3:Bucket"].ShouldBe("hrm-files");
        config["Files:S3:CreateBucket"].ShouldBe("false");
        config["Files:AllowedOwnerModules:0"].ShouldBe("CandidatePortal");

        // Без власного ключа хост не бере ключ Hrm.Web (лише облікові дані середовища).
        var bare = new ConfigurationManager();
        bare.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:HrmPublic"] = "Host=db;Username=hrm_public", ["Files:S3:AccessKey"] = "web-key", ["Files:S3:SecretKey"] = "web-secret"
        });
        PublicHost.Narrow(bare);
        bare["Files:S3:AccessKey"].ShouldBeNull();
        bare["Files:S3:SecretKey"].ShouldBeNull();
    }

    [Fact]
    public async Task Public_responses_carry_security_headers()
    {
        var response = await fx.PublicFactory.CreateClient().GetAsync($"{Pub}/template");
        response.Headers.GetValues("Referrer-Policy").Single().ShouldBe("no-referrer");
        response.Headers.GetValues("X-Content-Type-Options").Single().ShouldBe("nosniff");
        response.Headers.GetValues("Content-Security-Policy").Single().ShouldContain("frame-ancestors 'none'");
        response.Headers.GetValues("X-Frame-Options").Single().ShouldBe("DENY");
    }

    [Fact]
    public async Task Session_cookie_is_secure_unless_explicitly_relaxed()
    {
        var f = await Start();
        await using var factory = fx.CreatePublicFactory(insecureCookies: false);
        var http = factory.CreateClient();
        var code = await RequestCode(http, f);
        var response = await PostSession(http, f.Token, code);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("portal.session=")).ShouldContain("secure", Case.Insensitive);
    }

    [Fact]
    public async Task Candidate_uploads_accept_only_pdf_jpg_png_and_require_antivirus_outside_local()
    {
        var f = await Start();
        var http = await Login(f);

        // Загальний список Files дозволяє doc, але не для анкети.
        using (var content = new MultipartFormDataContent())
        {
            var part = new ByteArrayContent([0xD0, 0xCF, 0x11, 0xE0, 0, 0, 0, 0]);
            part.Headers.ContentType = new("application/msword");
            content.Add(part, "file", "passport.doc");
            (await http.PostAsync($"{Pub}/documents?kind=passport", content)).StatusCode.ShouldBe(HttpStatusCode.UnsupportedMediaType);
        }

        // Антивірус вимкнено: поза Local і тестами завантаження кандидата відхиляється.
        await using var staging = fx.CreatePublicFactory(environment: "Staging", settings: new() { ["Portal:PublicBaseUrl"] = "https://portal.test" });
        var stagingHttp = staging.CreateClient();
        var code = await RequestCode(stagingHttp, f);
        (await PostSession(stagingHttp, f.Token, code)).EnsureSuccessStatusCode();
        await SetToggle("files.antivirus", false);
        try
        {
            using var content = new MultipartFormDataContent();
            var part = new ByteArrayContent(Slice1Scenario.Pdf("no-av"));
            part.Headers.ContentType = new("application/pdf");
            content.Add(part, "file", "id.pdf");
            var rejected = await stagingHttp.PostAsync($"{Pub}/documents?kind=id_card", content);
            rejected.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
            (await rejected.Code()).ShouldBe("file_scan_unavailable");

            // У тестовому середовищі (як у Local) — прийнято зі статусом skipped і попередженням у журналі.
            using var local = new MultipartFormDataContent();
            var localPart = new ByteArrayContent(Slice1Scenario.Pdf("no-av-local"));
            localPart.Headers.ContentType = new("application/pdf");
            local.Add(localPart, "file", "id.pdf");
            var accepted = await http.PostAsync($"{Pub}/documents?kind=id_card", local);
            accepted.StatusCode.ShouldBe(HttpStatusCode.Created);
            (await accepted.Content.ReadFromJsonAsync<JsonNode>())!["scanStatus"]!.GetValue<string>().ShouldBe("skipped");
        }
        finally { await SetToggle("files.antivirus", true); }
    }

    [Fact]
    public async Task Parallel_uploads_do_not_exceed_the_document_limit()
    {
        var f = await Start();
        var http = await Login(f);
        for (var i = 0; i < 8; i++) await Upload(http, "other");
        var tasks = Enumerable.Range(0, 6).Select(async i =>
        {
            using var content = new MultipartFormDataContent();
            var part = new ByteArrayContent(Slice1Scenario.Pdf($"parallel-{i}"));
            part.Headers.ContentType = new("application/pdf");
            content.Add(part, "file", $"p{i}.pdf");
            return (await http.PostAsync($"{Pub}/documents?kind=other", content)).StatusCode;
        }).ToList();
        var codes = await Task.WhenAll(tasks);
        codes.ShouldAllBe(c => c == HttpStatusCode.Created || c == HttpStatusCode.Conflict || c == HttpStatusCode.UnprocessableEntity);
        (await Count($"portal.questionnaire_document where questionnaire_id = '{f.Questionnaire}'")).ShouldBeLessThanOrEqualTo(10);
        // Відхилені паралельні завантаження не лишили файлів без документа.
        (await Count($"files.file where owner_id = '{f.Questionnaire}'"))
            .ShouldBe(await Count($"portal.questionnaire_document where questionnaire_id = '{f.Questionnaire}'"));
    }

    [Fact]
    public async Task Inbox_lands_only_in_the_handlers_own_database_transaction()
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var messageId = Guid.NewGuid();
        sp.GetRequiredService<IdempotencyScope>().Begin(new InboxKey(messageId, "tests.inbox-owner"),
            new HashSet<Type> { typeof(NotificationsDbContext) });

        // Команда іншого модуля (Org) зберігає своє — inbox не забирає.
        var result = await sp.GetRequiredService<IDispatcher>().Send(
            new RegisterFutureEmployeeCommand(Guid.NewGuid().ToString("N"), "Тестовий", "Інбокс", null, null, null));
        result.PersonId.ShouldNotBeNull();
        (await Count($"platform.inbox_message where message_id = '{messageId}'")).ShouldBe(0);

        // Власний DbContext обробника — забирає, у тій самій транзакції.
        var db = sp.GetRequiredService<NotificationsDbContext>();
        db.InboxItems.Add(new InboxItem(Guid.NewGuid(), "t", "b", null, $"inbox-owner:{messageId}"));
        await db.SaveChangesAsync();
        (await Count($"platform.inbox_message where message_id = '{messageId}'")).ShouldBe(1);
    }
}
