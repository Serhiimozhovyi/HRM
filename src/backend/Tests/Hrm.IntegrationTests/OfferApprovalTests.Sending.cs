extern alias worker;
using System.Net;
using System.Text.Json.Nodes;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using RecruitingOffersJob = worker::Hrm.Worker.Jobs.RecruitingOffersJob;

namespace Hrm.IntegrationTests;

/// <summary>Лист кандидату, відповідь, сплив строку й блок «Прийнятий» (TDD offer-approval, PR 3).</summary>
public partial class OfferApprovalTests
{
    private async Task<Setup> Approved()
    {
        var a = await Arrange();
        await Submit(a);
        (await Decide(a.S.Manager, a, "manager", true)).EnsureSuccessStatusCode();
        (await Decide(a.Cnb, a, "salary", true)).EnsureSuccessStatusCode();
        await fx.Drain();
        return a;
    }

    private Task<string> CandidateEmail(Setup a) => fx.Sql<string>(
        $"select c.email as \"Value\" from recruit.candidate c join recruit.application a on a.candidate_id = c.id where a.id = '{a.Application}'");

    private static Task<HttpResponseMessage> Send(Setup a, bool sendLetter = true) => a.S.RecruiterEast.Post($"{a.Offer}/send", new { sendLetter });

    private static Task<HttpResponseMessage> Respond(Setup a, bool accepted, string? reason = null) =>
        a.S.RecruiterEast.Post($"{a.Offer}/response", new { accepted, reason });

    private async Task RunExpiry()
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        await new RecruitingOffersJob(sp.GetRequiredService<IFeatureToggles>(), sp.GetRequiredService<IRecruitingJobs>(), NullLogger<RecruitingOffersJob>.Instance).Run(CancellationToken.None);
    }

    [Fact]
    public async Task Candidate_letter_has_the_salary_but_the_recruiter_and_the_logs_do_not()
    {
        var started = DateTimeOffset.UtcNow;
        var draft = await Arrange();
        await Fails(await Send(draft), HttpStatusCode.Conflict, "offer_not_approved");

        var a = await Approved();
        var preview = await (await a.S.RecruiterEast.Get($"{a.Offer}/letter")).Content.ReadAsStringAsync();
        var shown = JsonNode.Parse(preview)!;
        shown["body"]!.GetValue<string>().ShouldContain("Оклад: прихований");
        shown["body"]!.GetValue<string>().ShouldContain("Графік 5/2");
        shown["canSendLetter"]!.GetValue<bool>().ShouldBeTrue();
        (await (await a.S.Hr.Get($"{a.Offer}/letter")).Content.ReadAsStringAsync()).ShouldNotContain("прихований");
        // Погоджувач не бачить ПІБ кандидата, керівник чужої вакансії — нічого.
        (await a.Cnb.Get($"{a.Offer}/letter")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await a.S.Manager.Post($"{a.Offer}/send", new { sendLetter = true })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var sent = await a.S.RecruiterEast.Read<JsonNode>(await Send(a));
        sent["status"]!.GetValue<string>().ShouldBe("sent");
        sent["salaryAmount"].ShouldBeNull();
        var email = await CandidateEmail(a);
        await fx.Drain();
        await fx.SendAllEmails();

        string body;
        lock (fx.Email.Sent) body = fx.Email.Sent.Single(m => m.To == email && m.Subject.Contains("Пропозиція роботи")).Body;
        (await View(a.S.RecruiterEast, a))["letterStatus"]!.GetValue<string>().ShouldBe("sent");
        string.Concat(body.Where(c => !char.IsWhiteSpace(c))).ShouldContain("Оклад:46239грн");
        body.ShouldContain("04.02.2030");
        body.ShouldContain("до 28.01.2030 включно");
        foreach (var source in new[]
                 {
                     $"select coalesce(string_agg(payload::text, '|'), '') as \"Value\" from platform.outbox_message where created_at >= '{started:O}'::timestamptz",
                     $"select coalesce(string_agg(changes::text, '|'), '') as \"Value\" from audit.change_log where occurred_at >= '{started:O}'::timestamptz",
                     $"select coalesce(string_agg(e::text, '|'), '') as \"Value\" from notify.email_outbox e where created_at >= '{started:O}'::timestamptz"
                 })
            string.Concat((await fx.Sql<string>(source)).Where(c => !char.IsWhiteSpace(c))).ShouldNotContain("46239", customMessage: source);
    }

    [Fact]
    public async Task Cancelled_before_delivery_sends_nothing_and_letterless_sending_works_without_email()
    {
        var a = await Approved();
        var email = await CandidateEmail(a);
        (await Send(a)).EnsureSuccessStatusCode();
        (await a.S.RecruiterEast.Post($"{a.Offer}/cancel")).EnsureSuccessStatusCode();
        await fx.Drain();
        await fx.SendAllEmails();
        lock (fx.Email.Sent) fx.Email.Sent.ShouldNotContain(m => m.To == email && m.Subject.Contains("Пропозиція роботи"));

        // Лист уже в черзі, але ще не пішов (вимкнена пошта, повтори SMTP): скасування прибирає і його.
        var c = await Approved();
        email = await CandidateEmail(c);
        (await Send(c)).EnsureSuccessStatusCode();
        await fx.Drain();
        (await View(c.S.RecruiterEast, c))["letterStatus"]!.GetValue<string>().ShouldBe("queued");
        (await c.S.RecruiterEast.Post($"{c.Offer}/cancel")).EnsureSuccessStatusCode();
        await fx.Drain();
        await fx.SendAllEmails();
        lock (fx.Email.Sent) fx.Email.Sent.ShouldNotContain(m => m.To == email && m.Subject.Contains("Пропозиція роботи"));

        var b = await Approved();
        await fx.Exec($"update recruit.candidate c set email = null from recruit.application a where a.candidate_id = c.id and a.id = '{b.Application}'");
        await Fails(await Send(b), HttpStatusCode.Conflict, "candidate_no_email");
        (await View(b.S.RecruiterEast, b))["current"]!["status"]!.GetValue<string>().ShouldBe("approved");
        (await b.S.RecruiterEast.Read<JsonNode>(await Send(b, sendLetter: false)))["letterNumber"]!.GetValue<int>().ShouldBe(0);
    }

    [Fact]
    public async Task Hired_needs_an_accepted_offer()
    {
        var a = await Approved();
        await Fails(await a.S.Move(a.S.RecruiterEast, a.Application, "hired", null, false, null), HttpStatusCode.Conflict, "offer_not_accepted");
        await Fails(await Respond(a, true), HttpStatusCode.Conflict, "offer_not_sent");
        (await Send(a)).EnsureSuccessStatusCode();
        await Fails(await a.S.Move(a.S.RecruiterEast, a.Application, "hired", null, false, null), HttpStatusCode.Conflict, "offer_not_accepted");
        (await a.S.RecruiterEast.Read<JsonNode>(await Respond(a, true)))["status"]!.GetValue<string>().ShouldBe("accepted");
        await fx.Drain();
        (await fx.Sql<string>($"select coalesce(string_agg(body, ' '), '') as \"Value\" from notify.inbox_item where user_id = '{a.S.ManagerUser.Id}' and dedupe_key like 'recruiting.offer.response%'"))
            .ShouldContain("кандидат прийняв");
        (await a.S.RecruiterEast.Post($"{a.Offer}/cancel")).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        // Помилкову відповідь можна виправити, доки кандидата не прийнято.
        await Fails(await Respond(a, true), HttpStatusCode.Conflict, "offer_not_sent");
        (await Respond(a, false, "Помилка введення")).EnsureSuccessStatusCode();
        await Fails(await a.S.Move(a.S.RecruiterEast, a.Application, "hired", null, false, null), HttpStatusCode.Conflict, "offer_not_accepted");
        (await Respond(a, true)).EnsureSuccessStatusCode();
        await a.S.MoveOk(a.S.RecruiterEast, a.Application, "hired", sendLetter: false);
        (await View(a.S.Hr, a))["current"]!["status"]!.GetValue<string>().ShouldBe("accepted");
    }

    [Fact]
    public async Task Decline_needs_a_reason_and_allows_a_new_version()
    {
        var a = await Approved();
        (await Send(a, sendLetter: false)).EnsureSuccessStatusCode();
        await Fails(await Respond(a, false, " "), HttpStatusCode.UnprocessableEntity, "offer_decline_reason_required");
        var declined = await a.S.RecruiterEast.Read<JsonNode>(await Respond(a, false, "Вигадана причина-7391"));
        declined["status"]!.GetValue<string>().ShouldBe("declined");
        // Причина — дані кандидата: рекрутер бачить, C&B — ні.
        (await View(a.S.RecruiterEast, a))["current"]!["declineReason"]!.GetValue<string>().ShouldContain("7391");
        (await View(a.Cnb, a)).ToJsonString().ShouldNotContain("7391");
        await fx.Drain();
        foreach (var table in new[] { "platform.outbox_message", "audit.change_log", "notify.inbox_item", "notify.email_outbox" })
            (await fx.Sql<string>($"select coalesce(string_agg(t::text, '|'), '') as \"Value\" from {table} t")).ShouldNotContain("причина-7391", customMessage: table);
        await Fill(a);
        (await View(a.S.RecruiterEast, a))["current"]!["version"]!.GetValue<int>().ShouldBe(2);
    }

    [Fact]
    public async Task Offer_expires_after_the_last_day_and_a_late_answer_is_still_recorded()
    {
        var a = await Approved();
        (await Send(a, sendLetter: false)).EnsureSuccessStatusCode();
        async Task RespondBy(string sql) => await fx.Exec($"update recruit.offer set respond_by = {sql} where application_id = '{a.Application}'");
        async Task<string> Status() => (await View(a.S.Hr, a))["current"]!["status"]!.GetValue<string>();

        await RespondBy("(now() at time zone 'Europe/Kyiv')::date");
        await RunExpiry();
        (await Status()).ShouldBe("sent");
        await RespondBy("(now() at time zone 'Europe/Kyiv')::date - 1");
        await RunExpiry();
        (await Status()).ShouldBe("expired");
        await fx.Drain();
        (await fx.Sql<string>($"select coalesce(string_agg(body, ' '), '') as \"Value\" from notify.inbox_item where user_id = '{a.S.RecruiterEastUser.Id}' and dedupe_key like 'recruiting.offer.response%'"))
            .ShouldContain("немає відповіді у строк");
        (await Respond(a, true)).EnsureSuccessStatusCode();
        (await Status()).ShouldBe("accepted");
    }

    [Fact]
    public async Task Offer_stage_letter_is_replaced_by_the_offer_letter()
    {
        var a = await Arrange(toOfferStage: false);
        var preview = await a.S.RecruiterEast.Read<JsonNode>(await a.S.RecruiterEast.Get($"{Api}/applications/{a.Application}/letter-preview?stage=offer"));
        preview["body"].ShouldBeNull();
        var moved = await a.S.RecruiterEast.Read<JsonNode>(await a.S.Move(a.S.RecruiterEast, a.Application, "offer", null, true, null));
        moved["letter"]!["status"]!.GetValue<string>().ShouldBe("no_template");
        var email = await CandidateEmail(a);
        await fx.Drain();
        await fx.SendAllEmails();
        lock (fx.Email.Sent) fx.Email.Sent.ShouldNotContain(m => m.To == email && m.Subject.Contains("Пропозиція роботи"));
    }

    [Fact]
    public async Task Resending_replaces_the_queued_letter_and_uses_the_new_address()
    {
        var a = await Approved();
        var old = await CandidateEmail(a);
        await Fails(await a.S.RecruiterEast.Post($"{a.Offer}/send", new { sendLetter = true, rowVersion = 1 }), HttpStatusCode.Conflict, "concurrent_update");
        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'recruiting.letters'");
        try { await Fails(await Send(a), HttpStatusCode.Conflict, "letters_disabled"); }
        finally { await fx.Exec("update settings.feature_toggle set enabled = true where key = 'recruiting.letters'"); }

        (await Send(a)).EnsureSuccessStatusCode();
        await fx.Drain();
        var fresh = "new-" + old;
        await fx.Exec($"update recruit.candidate c set email = '{fresh}' from recruit.application a where a.candidate_id = c.id and a.id = '{a.Application}'");
        (await a.S.RecruiterEast.Read<JsonNode>(await Send(a)))["letterNumber"]!.GetValue<int>().ShouldBe(2);
        await fx.Drain();
        await fx.SendAllEmails();
        lock (fx.Email.Sent)
        {
            fx.Email.Sent.ShouldNotContain(m => m.To == old && m.Subject.Contains("Пропозиція роботи"));
            fx.Email.Sent.Count(m => m.To == fresh && m.Subject.Contains("Пропозиція роботи")).ShouldBe(1);
        }
    }

    [Fact]
    public async Task Hired_without_the_block_leaves_the_sent_offer_and_never_expires_it()
    {
        var a = await Approved();
        (await Send(a, sendLetter: false)).EnsureSuccessStatusCode();
        var rules = await a.S.Hr.Read<JsonNode>(await a.S.Hr.Put($"{Api}/vacancies/{a.Vacancy}/offer-rules", new { offerRequired = false }));
        rules["offerRequired"]!.GetValue<bool>().ShouldBeFalse();
        rules["hrbpApproval"]!.GetValue<bool>().ShouldBeFalse();
        await a.S.MoveOk(a.S.RecruiterEast, a.Application, "hired", sendLetter: false);
        await fx.Exec($"update recruit.offer set respond_by = current_date - 5 where application_id = '{a.Application}'");
        await RunExpiry();
        (await View(a.S.Hr, a))["current"]!["status"]!.GetValue<string>().ShouldBe("sent");
    }

    [Fact]
    public async Task Toggle_off_switches_the_hired_block_off()
    {
        var a = await Approved();
        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'recruiting.offer'");
        await a.S.MoveOk(a.S.RecruiterEast, a.Application, "hired", sendLetter: false);
    }

    [Fact]
    public async Task Accepted_offer_gives_the_onboarding_case_its_start_date_and_probation_end()
    {
        var a = await Approved();
        var start = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(20);
        await fx.Exec($"update recruit.offer set start_date = '{start:yyyy-MM-dd}' where application_id = '{a.Application}'");
        (await Send(a, sendLetter: false)).EnsureSuccessStatusCode();
        (await Respond(a, accepted: true)).EnsureSuccessStatusCode();
        await a.S.MoveOk(a.S.RecruiterEast, a.Application, "hired", sendLetter: false);
        await fx.Drain();

        var where = $"from onboard.onboarding_case where application_id = '{a.Application}'";
        (await fx.Sql<DateOnly?>($"select start_date as \"Value\" {where}")).ShouldBe(start);
        (await fx.Sql<DateOnly?>($"select probation_end_date as \"Value\" {where}")).ShouldBe(start.AddMonths(3).AddDays(-1));
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from onboard.checkpoint where case_id = (select id {where})")).ShouldBeGreaterThan(0);
    }
}
