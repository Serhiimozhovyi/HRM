extern alias worker;
using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using Hangfire;
using Hrm.Modules.Notifications.Contracts;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Microsoft.Extensions.Logging.Abstractions;
using RecruitingSlaJob = worker::Hrm.Worker.Jobs.RecruitingSlaJob;
using VacancyAgeJob = worker::Hrm.Worker.Jobs.VacancyAgeJob;

namespace Hrm.IntegrationTests;

[Collection("hrm")]
public class PipelineTests(HrmFixture fx)
{
    private const string Api = "/api/v1/recruiting";

    private async Task<(Slice1Scenario S, Guid Vacancy, Guid Candidate, Guid Application, string Email)> Started(
        int openings = 1, string name = "Тарас Бондаренко", bool sendLetter = true)
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy(openings);
        var email = Slice1Scenario.UniqueEmail("tb");
        var candidate = await s.NewCandidate(s.RecruiterEast, name, email);
        var application = await s.Apply(s.RecruiterEast, vacancy, candidate, sendLetter);
        return (s, vacancy, candidate, application, email);
    }

    private Task<int> Letters(string email) =>
        fx.Sql<int>($"select count(*)::int as \"Value\" from notify.email_outbox where to_email = '{email}' and recipient_kind = 'external_email'");

    private async Task<JsonNode> Card(ApiClient client, Guid application) =>
        await client.Read<JsonNode>(await client.Get($"{Api}/applications/{application}"));

    [Fact]
    public async Task Application_starts_on_the_first_stage_with_history_and_sla_and_moves_through_the_funnel_to_hired()
    {
        var (s, vacancy, candidate, application, _) = await Started();

        var card = await Card(s.RecruiterEast, application);
        card["application"]!["stage"]!.GetValue<string>().ShouldBe("received");
        card["application"]!["status"]!.GetValue<string>().ShouldBe("active");
        var entered = card["application"]!["stageEnteredAt"]!.GetValue<DateTimeOffset>();
        card["application"]!["slaDueAt"]!.GetValue<DateTimeOffset>().ShouldBe(entered.AddDays(2));
        card["application"]!["isOverdue"]!.GetValue<bool>().ShouldBeFalse();
        card["stages"]!.AsArray().Count.ShouldBe(1);
        card["stages"]![0]!["fromStage"].ShouldBeNull();

        var sla = new Dictionary<string, int> { ["screening"] = 3, ["hr_interview"] = 5, ["manager_interview"] = 5, ["security_check"] = 5, ["psych_check"] = 5, ["offer"] = 3 };
        foreach (var (stage, days) in sla)
        {
            var moved = await s.Move(s.RecruiterEast, application, stage, $"Перехід на {stage}");
            moved.StatusCode.ShouldBe(HttpStatusCode.OK);
            var dto = await s.RecruiterEast.Read<JsonNode>(moved);
            dto["stage"]!.GetValue<string>().ShouldBe(stage);
            dto["slaDueAt"]!.GetValue<DateTimeOffset>().ShouldBe(dto["stageEnteredAt"]!.GetValue<DateTimeOffset>().AddDays(days));
        }
        var hired = await s.RecruiterEast.Read<JsonNode>(await s.Move(s.RecruiterEast, application, "hired", "Вітаємо в команді"));
        hired["status"]!.GetValue<string>().ShouldBe("hired");
        hired["slaDueAt"].ShouldBeNull();

        card = await Card(s.RecruiterEast, application);
        var history = card["stages"]!.AsArray();
        history.Select(t => t!["toStage"]!.GetValue<string>()).ShouldBe(["received", "screening", "hr_interview", "manager_interview", "security_check", "psych_check", "offer", "hired"]);
        history.Skip(1).Select(t => t!["fromStage"]!.GetValue<string>()).ShouldBe(["received", "screening", "hr_interview", "manager_interview", "security_check", "psych_check", "offer"]);
        history.ShouldAllBe(t => t!["byName"]!.GetValue<string>() == s.RecruiterEastUser.Name);
        history[^1]!["comment"]!.GetValue<string>().ShouldBe("Вітаємо в команді");
        history.ShouldAllBe(t => t!["at"] != null);

        var board = await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Get($"{Api}/vacancies/{vacancy}/board"));
        var columns = board["columns"]!.AsArray();
        columns.Count.ShouldBe(9);
        columns.Single(c => c!["stage"]!["code"]!.GetValue<string>() == "hired")!["cards"]!.AsArray().Single()!["candidateId"]!.GetValue<Guid>().ShouldBe(candidate);
        columns.Where(c => c!["stage"]!["code"]!.GetValue<string>() != "hired").ShouldAllBe(c => c!["cards"]!.AsArray().Count == 0);
    }

    [Fact]
    public async Task Terminal_stages_close_the_application_and_invalid_moves_are_rejected()
    {
        var (s, _, _, application, _) = await Started();

        (await s.Move(s.RecruiterEast, application, "received")).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await s.Move(s.RecruiterEast, application, "no_such_stage")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var noReason = await s.Move(s.RecruiterEast, application, "rejected");
        noReason.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await s.Move(s.RecruiterEast, application, "")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var rejected = await s.RecruiterEast.Read<JsonNode>(await s.Move(s.RecruiterEast, application, "rejected", rejectReason: "Не підходить за досвідом"));
        rejected["status"]!.GetValue<string>().ShouldBe("rejected");
        rejected["rejectReason"]!.GetValue<string>().ShouldBe("Не підходить за досвідом");
        rejected["slaDueAt"].ShouldBeNull();

        var after = await s.Move(s.RecruiterEast, application, "screening");
        after.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await after.Code()).ShouldBe("application_not_active");
        (await s.Move(s.RecruiterEast, application, "hired")).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from recruit.stage_transition where application_id = '{application}'")).ShouldBe(2);

        // Ролі без права переміщення не можуть рухати кандидата.
        var (s2, _, _, application2, _) = await Started();
        (await s2.Move(s2.Manager, application2, "screening")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Vacancy_closes_when_hires_reach_the_number_of_openings()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy(headcount: 2);
        var apps = new List<Guid>();
        for (var i = 0; i < 3; i++)
            apps.Add(await s.Apply(s.RecruiterEast, vacancy, await s.NewCandidate(s.RecruiterEast, $"Кандидат Номер{i}")));

        await s.MoveOk(s.RecruiterEast, apps[0], "hired");
        var detail = await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Get($"{Api}/vacancies/{vacancy}"));
        detail["vacancy"]!["status"]!.GetValue<string>().ShouldBe("open");
        detail["vacancy"]!["hired"]!.GetValue<int>().ShouldBe(1);

        await s.MoveOk(s.RecruiterEast, apps[1], "hired");
        detail = await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Get($"{Api}/vacancies/{vacancy}"));
        detail["vacancy"]!["status"]!.GetValue<string>().ShouldBe("closed");
        detail["vacancy"]!["closedAt"].ShouldNotBeNull();
        detail["vacancy"]!["hired"]!.GetValue<int>().ShouldBe(2);
        detail["applicationsTotal"]!.GetValue<int>().ShouldBe(3);
        detail["applicationsActive"]!.GetValue<int>().ShouldBe(0);
        (await fx.Sql<int>($"select hired_count as \"Value\" from recruit.vacancy where id = '{vacancy}'")).ShouldBe(2);

        // Закриття знімає решту активних заявок у тій самій транзакції: статус, причина й запис в історії, без листа.
        var withdrawn = await Card(s.RecruiterEast, apps[2]);
        withdrawn["application"]!["status"]!.GetValue<string>().ShouldBe("withdrawn");
        withdrawn["application"]!["rejectReason"]!.GetValue<string>().ShouldBe("Вакансію закрито");
        withdrawn["application"]!["slaDueAt"].ShouldBeNull();
        var last = withdrawn["stages"]!.AsArray().Last()!;
        last["toStage"]!.GetValue<string>().ShouldBe("withdrawn");
        last["comment"]!.GetValue<string>().ShouldBe("Вакансію закрито");
        last["letterSent"]!.GetValue<bool>().ShouldBeFalse();
        // Події: створення заявки й службове «знято» (без листа й сповіщення керівника) — для Candidate Portal.
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from platform.outbox_message where type = 'recruiting.application-stage-changed' and payload->>'ApplicationId' = '{apps[2]}'")).ShouldBe(2);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from platform.outbox_message where type = 'recruiting.application-stage-changed' and payload->>'ApplicationId' = '{apps[2]}' and payload->>'ToStage' = 'withdrawn' and payload->>'SendLetter' = 'false' and payload->>'NotifyManager' = 'false'")).ShouldBe(1);

        // Знятого кандидата перемістити не можна, найняти третього теж; нових кандидатів на закриту вакансію додати теж.
        var third = await s.Move(s.RecruiterEast, apps[2], "hired");
        third.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await third.Code()).ShouldBe("application_not_active");
        var late = await s.NewCandidate(s.RecruiterEast, "Запізнілий Кандидат");
        var lateApply = await s.RecruiterEast.Post($"{Api}/vacancies/{vacancy}/applications", new { candidateId = late });
        lateApply.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await lateApply.Code()).ShouldBe("vacancy_closed");
    }

    [Fact]
    public async Task Parallel_hires_never_exceed_the_number_of_openings()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy(headcount: 2);
        var apps = new List<Guid>();
        for (var i = 0; i < 4; i++)
            apps.Add(await s.Apply(s.RecruiterEast, vacancy, await s.NewCandidate(s.RecruiterEast, $"Паралельний Найм{i}")));

        var results = await Task.WhenAll(apps.Select(app => s.Move(s.RecruiterEast, app, "hired")));

        var ok = results.Count(r => r.StatusCode == HttpStatusCode.OK);
        ok.ShouldBe(2);
        results.Where(r => r.StatusCode != HttpStatusCode.OK).ShouldAllBe(r => r.StatusCode == HttpStatusCode.Conflict);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from recruit.application where vacancy_id = '{vacancy}' and status = 'Hired'")).ShouldBe(2);
        (await fx.Sql<int>($"select hired_count as \"Value\" from recruit.vacancy where id = '{vacancy}'")).ShouldBe(2);
        (await fx.Sql<string>($"select status as \"Value\" from recruit.vacancy where id = '{vacancy}'")).ShouldBe("closed");
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from recruit.application where vacancy_id = '{vacancy}' and status = 'Active'")).ShouldBe(0);
    }

    [Fact]
    public async Task One_candidate_cannot_be_added_twice_to_the_same_vacancy()
    {
        var (s, vacancy, candidate, _, _) = await Started();

        var again = await s.RecruiterEast.Post($"{Api}/vacancies/{vacancy}/applications", new { candidateId = candidate });

        again.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await again.Code()).ShouldBe("application_exists");
    }

    [Fact]
    public async Task Candidate_letter_is_queued_once_even_if_the_event_is_dispatched_twice()
    {
        var (s, _, _, application, email) = await Started();
        await s.MoveOk(s.RecruiterEast, application, "hr_interview");

        await fx.Drain();
        // Подію «резюме отримано» + «запрошення»: два листи, по одному на перехід.
        (await Letters(email)).ShouldBe(2);

        // Повторна доставка тих самих подій нічого не додає.
        await fx.Exec($"update platform.outbox_message set status = 'pending', next_attempt_at = now() where type = 'recruiting.application-stage-changed' and payload->>'ApplicationId' = '{application}'");
        await fx.Drain();
        (await Letters(email)).ShouldBe(2);

        var subjects = new List<string>();
        await fx.SendAllEmails();
        subjects.AddRange(fx.Email.Sent.Where(m => m.To == email).Select(m => m.Subject));
        subjects.Count.ShouldBe(2);
        subjects.ShouldContain(x => x.Contains("Ми отримали ваше резюме"));
        subjects.ShouldContain(x => x.Contains("Запрошення на співбесіду"));
        var invite = fx.Email.Sent.Single(m => m.To == email && m.Subject.Contains("Запрошення"));
        invite.Body.ShouldContain("Тарас Бондаренко");
        invite.Body.ShouldContain("Менеджер з продажу");
        (await fx.Sql<string>($"select recipient_kind as \"Value\" from notify.email_outbox where to_email = '{email}' limit 1")).ShouldBe("external_email");
    }

    [Fact]
    public async Task Letter_is_not_queued_when_send_letter_is_false_or_the_stage_has_no_template()
    {
        var (s, _, _, application, email) = await Started(sendLetter: false);

        await s.MoveOk(s.RecruiterEast, application, "hr_interview", sendLetter: false);
        await s.MoveOk(s.RecruiterEast, application, "psych_check"); // у етапу немає шаблону
        await fx.Drain();

        (await Letters(email)).ShouldBe(0);
        var history = (await Card(s.RecruiterEast, application))["stages"]!.AsArray();
        history.ShouldAllBe(t => !t!["letterSent"]!.GetValue<bool>());

        // А з sendLetter=true лист іде.
        await s.MoveOk(s.RecruiterEast, application, "offer");
        await fx.Drain();
        (await Letters(email)).ShouldBe(1);
        (await Card(s.RecruiterEast, application))["stages"]!.AsArray().Last()!["letterSent"]!.GetValue<bool>().ShouldBeTrue();
    }

    [Fact]
    public async Task Letter_is_not_queued_when_the_letters_toggle_is_off_or_the_candidate_has_no_email()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var noEmail = await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Post($"{Api}/candidates", new
        {
            fullName = "Без Пошти", phones = new[] { Slice1Scenario.RandomPhoneDigits() }, sourceCode = "referral", consentGivenOn = "2026-12-01"
        }));
        var app1 = await s.Apply(s.RecruiterEast, vacancy, noEmail["id"]!.GetValue<Guid>());
        await s.MoveOk(s.RecruiterEast, app1, "hr_interview");
        await fx.Drain();
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from notify.email_outbox where dedupe_key in (select 'application.stage-changed:' || id from recruit.stage_transition where application_id = '{app1}')")).ShouldBe(0);

        var email = Slice1Scenario.UniqueEmail("off");
        var candidate = await s.NewCandidate(s.RecruiterEast, "Лист Вимкнено", email);
        var app2 = await s.Apply(s.RecruiterEast, vacancy, candidate);
        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'recruiting.letters'");
        try
        {
            await s.MoveOk(s.RecruiterEast, app2, "hr_interview");
            await fx.Drain();
            (await Letters(email)).ShouldBe(0);
            (await s.RecruiterEast.Get($"{Api}/applications/{app2}/letter-preview?stage=offer")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }
        finally { await fx.Exec("update settings.feature_toggle set enabled = true where key = 'recruiting.letters'"); }
    }

    [Fact]
    public async Task Letter_preview_returns_the_rendered_text_before_sending()
    {
        var (s, _, _, application, email) = await Started();

        var preview = await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Get($"{Api}/applications/{application}/letter-preview?stage=offer"));
        preview["hasTemplate"]!.GetValue<bool>().ShouldBeTrue();
        preview["candidateHasEmail"]!.GetValue<bool>().ShouldBeTrue();
        preview["subject"]!.GetValue<string>().ShouldContain("Пропозиція роботи");
        preview["body"]!.GetValue<string>().ShouldContain("Тарас Бондаренко");
        preview["body"]!.GetValue<string>().ShouldContain("Менеджер з продажу");

        var none = await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Get($"{Api}/applications/{application}/letter-preview?stage=screening"));
        none["hasTemplate"]!.GetValue<bool>().ShouldBeFalse();
        none["body"].ShouldBeNull();
        (await s.RecruiterEast.Get($"{Api}/applications/{application}/letter-preview?stage=zzz")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        await fx.Drain();
        // Перегляд нічого не ставить у чергу: лише лист «резюме отримано» від створення заявки.
        (await Letters(email)).ShouldBe(1);
    }

    [Fact]
    public async Task Hiring_manager_is_notified_in_app_and_by_email_once_when_the_candidate_reaches_manager_interview()
    {
        var (s, _, _, application, _) = await Started();
        await s.MoveOk(s.RecruiterEast, application, "screening");
        await fx.Drain();
        // Про погоджену заявку на підбір керівник уже знає; про скринінг — ні.
        (await s.Manager.Read<JsonNode>(await s.Manager.Get("/api/v1/notifications")))["items"]!.AsArray()
            .ShouldAllBe(i => i!["title"]!.GetValue<string>().StartsWith("Заявку погоджено"));

        await s.MoveOk(s.RecruiterEast, application, "manager_interview");
        await fx.Drain();
        await fx.Exec($"update platform.outbox_message set status = 'pending', next_attempt_at = now() where type = 'recruiting.application-stage-changed' and payload->>'ApplicationId' = '{application}'");
        await fx.Drain();

        var inbox = await s.Manager.Read<JsonNode>(await s.Manager.Get("/api/v1/notifications"));
        var notice = inbox["items"]!.AsArray().Single(i => !i!["title"]!.GetValue<string>().StartsWith("Заявку погоджено"))!;
        notice["title"]!.GetValue<string>().ShouldContain("Співбесіда з керівником");
        notice["body"]!.GetValue<string>().ShouldContain("Тарас Бондаренко");
        notice["link"]!.GetValue<string>().ShouldContain(application.ToString());
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from notify.email_outbox where to_email = '{s.ManagerUser.Email}' and dedupe_key like 'application.manager-notice:%'")).ShouldBe(1);
        // Рекрутер і чужий керівник сповіщення не отримують.
        (await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Get("/api/v1/notifications")))["items"]!.AsArray()
            .ShouldNotContain(i => i!["title"]!.GetValue<string>().Contains("Співбесіда з керівником"));
        // Кандидату пішов лист «передано керівнику».
        (await fx.Sql<int>("select count(*)::int as \"Value\" from notify.email_outbox where subject like 'Ваше резюме передано керівнику%' and recipient_kind = 'external_email'")).ShouldBeGreaterThanOrEqualTo(1);
    }

    [Fact]
    public async Task Audit_log_holds_no_candidate_name_or_email_after_a_stage_move_with_letters_and_notifications()
    {
        var (s, _, _, application, email) = await Started(name: "Аудитенко Безперсональний");
        await s.MoveOk(s.RecruiterEast, application, "screening");
        await s.MoveOk(s.RecruiterEast, application, "manager_interview");
        await fx.Drain();
        await fx.SendAllEmails();

        (await fx.Sql<int>($"select count(*)::int as \"Value\" from notify.inbox_item where body like '%Аудитенко%'")).ShouldBeGreaterThan(0);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from notify.email_outbox where to_email = '{email}'")).ShouldBeGreaterThan(0);
        (await fx.Sql<int>("select count(*)::int as \"Value\" from audit.change_log where changes::text like '%Аудитенко%' or changes::text like '%Безперсональний%'")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from audit.change_log where changes::text like '%{email}%'")).ShouldBe(0);
        (await fx.Sql<int>("select count(*)::int as \"Value\" from audit.change_log where entity_type in ('InboxItem', 'EmailOutboxItem') and changes::text like '%Співбесіда%'")).ShouldBe(0);
    }

    [Fact]
    public async Task Hiring_card_collects_requirements_scorecards_comments_and_the_managers_decision()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy(fields: new { reason = "Розширення команди", requirements = new[] { "Досвід продажів від 2 років" } });
        var candidate = await s.NewCandidate(s.RecruiterEast, "Оксана Лисенко");
        var application = await s.Apply(s.RecruiterEast, vacancy, candidate);
        await s.MoveOk(s.RecruiterEast, application, "manager_interview");

        // Керівник: оцінка, коментар, рішення.
        var scorecard = await s.Manager.Post($"{Api}/applications/{application}/scorecards", new
        {
            scores = new Dictionary<string, int> { ["Комунікація"] = 5, ["Досвід"] = 4 }, recommendation = "yes", comment = "Сильна кандидатка"
        });
        scorecard.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await s.RecruiterEast.Post($"{Api}/applications/{application}/comments", new { text = "Зв'язалися, готова вийти за 2 тижні" })).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await s.Manager.Post($"{Api}/applications/{application}/decision", new { decision = "approve", comment = "Беремо" })).StatusCode.ShouldBe(HttpStatusCode.Created);

        var card = await Card(s.Manager, application);
        card["candidate"]!["fullName"]!.GetValue<string>().ShouldBe("Оксана Лисенко");
        card["vacancy"]!["title"]!.GetValue<string>().ShouldBe("Менеджер з продажу");
        card["requirements"]!["requirements"]![0]!.GetValue<string>().ShouldBe("Досвід продажів від 2 років");
        card["recruiterName"]!.GetValue<string>().ShouldBe(s.RecruiterEastUser.Name);
        var card1 = card["scorecards"]![0]!;
        card1["stage"]!.GetValue<string>().ShouldBe("manager_interview");
        card1["scores"]!["Комунікація"]!.GetValue<int>().ShouldBe(5);
        card1["recommendation"]!.GetValue<string>().ShouldBe("yes");
        card1["authorName"]!.GetValue<string>().ShouldBe(s.ManagerUser.Name);
        card["comments"]!.AsArray().Count.ShouldBe(1);
        card["decision"]!["decision"]!.GetValue<string>().ShouldBe("approve");
        card["decision"]!["byName"]!.GetValue<string>().ShouldBe(s.ManagerUser.Name);
        card["stages"]!.AsArray().Count.ShouldBe(2);

        // Валідація й права.
        (await s.Manager.Post($"{Api}/applications/{application}/scorecards", new { scores = new Dictionary<string, int> { ["x"] = 6 }, recommendation = "yes" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await s.Manager.Post($"{Api}/applications/{application}/scorecards", new { scores = new Dictionary<string, int>(), recommendation = "yes" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await s.Manager.Post($"{Api}/applications/{application}/scorecards", new { scores = new Dictionary<string, int> { ["x"] = 3 }, recommendation = "maybe" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await s.Manager.Post($"{Api}/applications/{application}/decision", new { decision = "reject" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await s.Manager.Post($"{Api}/applications/{application}/decision", new { decision = "maybe" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await s.Manager.Post($"{Api}/applications/{application}/comments", new { text = "" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await s.RecruiterEast.Post($"{Api}/applications/{application}/decision", new { decision = "approve" })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var westManager = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, s.Org.West));
        (await westManager.Post($"{Api}/applications/{application}/decision", new { decision = "approve" })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await westManager.Get($"{Api}/applications/{application}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Після закриття заявки рішення не приймається.
        await s.MoveOk(s.RecruiterEast, application, "rejected", rejectReason: "Передумала");
        (await s.Manager.Post($"{Api}/applications/{application}/decision", new { decision = "approve" })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Publications_are_recorded_by_hand_and_the_text_is_generated_without_internal_fields()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy(headcount: 2, fields: new
        {
            reason = "Внутрішня причина відкриття",
            description = "Продаж агропродукції",
            requirements = new[] { "Досвід від 2 років", "Водійські права" },
            conditions = "Офіційне працевлаштування"
        });

        var text = await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Get($"{Api}/vacancies/{vacancy}/publication-text"));
        var body = text["text"]!.GetValue<string>();
        body.ShouldStartWith("Менеджер з продажу");
        body.ShouldContain("Вимоги:");
        body.ShouldContain("- Досвід від 2 років");
        body.ShouldContain("- Водійські права");
        body.ShouldContain("Продаж агропродукції");
        body.ShouldContain("Кількість місць: 2");
        body.ShouldNotContain("Внутрішня причина");

        (await s.RecruiterEast.Post($"{Api}/vacancies/{vacancy}/publications", new { site = "", url = "https://work.ua/1", publishedOn = "2026-12-09" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await s.RecruiterEast.Post($"{Api}/vacancies/{vacancy}/publications", new { site = "work.ua", url = "javascript:alert(1)", publishedOn = "2026-12-09" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await s.Manager.Post($"{Api}/vacancies/{vacancy}/publications", new { site = "work.ua", url = "https://work.ua/1", publishedOn = "2026-12-09" })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await s.RecruiterWest.Post($"{Api}/vacancies/{vacancy}/publications", new { site = "work.ua", url = "https://work.ua/1", publishedOn = "2026-12-09" })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await s.RecruiterWest.Get($"{Api}/vacancies/{vacancy}/publication-text")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var created = await s.RecruiterEast.Post($"{Api}/vacancies/{vacancy}/publications", new { site = "work.ua", url = "https://www.work.ua/jobs/123/", publishedOn = "2026-12-09" });
        created.StatusCode.ShouldBe(HttpStatusCode.Created);
        var detail = await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Get($"{Api}/vacancies/{vacancy}"));
        var publication = detail["publications"]!.AsArray().Single()!;
        publication["site"]!.GetValue<string>().ShouldBe("work.ua");
        publication["url"]!.GetValue<string>().ShouldBe("https://www.work.ua/jobs/123/");
        publication["publishedOn"]!.GetValue<string>().ShouldBe("2026-12-09");
        publication["byName"]!.GetValue<string>().ShouldBe(s.RecruiterEastUser.Name);
    }

    [Fact]
    public async Task Overdue_sla_notifies_the_recruiter_once_per_stage()
    {
        var (s, _, _, application, _) = await Started();
        await fx.Exec($"update recruit.application set sla_due_at = now() - interval '1 hour' where id = '{application}'");
        (await Card(s.RecruiterEast, application))["application"]!["isOverdue"]!.GetValue<bool>().ShouldBeTrue();

        (await RunSla()).ShouldBeGreaterThanOrEqualTo(1);
        (await RunSla()).ShouldBe(0);
        await fx.Drain();
        await fx.Drain();

        var overdueEvents = $"select count(*)::int as \"Value\" from platform.outbox_message where type = 'recruiting.application-sla-overdue' and payload->>'ApplicationId' = '{application}'";
        (await fx.Sql<int>(overdueEvents)).ShouldBe(1);
        var inbox = (await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Get("/api/v1/notifications")))["items"]!.AsArray();
        inbox.Count(i => i!["title"]!.GetValue<string>().StartsWith("Прострочено етап")).ShouldBe(1);
        inbox.Single(i => i!["title"]!.GetValue<string>().StartsWith("Прострочено етап"))!["body"]!.GetValue<string>().ShouldContain("Тарас Бондаренко");

        // Новий етап — нове сповіщення, коли він знову прострочиться.
        await s.MoveOk(s.RecruiterEast, application, "screening");
        (await RunSla()).ShouldBe(0);
        await fx.Exec($"update recruit.application set sla_due_at = now() - interval '1 hour' where id = '{application}'");
        (await RunSla()).ShouldBeGreaterThanOrEqualTo(1);
        (await fx.Sql<int>(overdueEvents)).ShouldBe(2);
        await fx.Drain();
        (await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Get("/api/v1/notifications")))["items"]!.AsArray()
            .Count(i => i!["title"]!.GetValue<string>().StartsWith("Прострочено етап")).ShouldBe(2);

        // Закрита заявка не прострочується.
        await s.MoveOk(s.RecruiterEast, application, "hired");
        await fx.Exec($"update recruit.application set sla_due_at = now() - interval '1 hour', sla_notified_at = null where id = '{application}'");
        await RunSla();
        (await fx.Sql<int>(overdueEvents)).ShouldBe(2);
    }

    [Fact]
    public async Task Vacancy_age_notifies_recruiters_and_hrbp_once_per_threshold()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var hrbp = fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.Subtree, s.Org.Sales));
        var events = $"select count(*)::int as \"Value\" from platform.outbox_message where type = 'recruiting.vacancy-age-threshold' and payload->>'VacancyId' = '{vacancy}'";

        await RunAge();
        (await fx.Sql<int>(events)).ShouldBe(0);

        await fx.Exec($"update recruit.vacancy set opened_at = now() - interval '61 days' where id = '{vacancy}'");
        (await RunAge()).ShouldBeGreaterThanOrEqualTo(1);
        (await RunAge()).ShouldBe(0);
        (await fx.Sql<int>(events)).ShouldBe(1);
        await fx.Drain();
        await fx.Drain();
        foreach (var client in new[] { s.RecruiterEast, hrbp })
            (await client.Read<JsonNode>(await client.Get("/api/v1/notifications")))["items"]!.AsArray()
                .Count(i => i!["title"]!.GetValue<string>().Contains("понад 60 днів")).ShouldBe(1);
        (await s.RecruiterWest.Read<JsonNode>(await s.RecruiterWest.Get("/api/v1/notifications")))["items"]!.AsArray().ShouldBeEmpty();

        await fx.Exec($"update recruit.vacancy set opened_at = now() - interval '95 days' where id = '{vacancy}'");
        await RunAge();
        await RunAge();
        (await fx.Sql<int>(events)).ShouldBe(2);
        await fx.Drain();
        (await hrbp.Read<JsonNode>(await hrbp.Get("/api/v1/notifications")))["items"]!.AsArray()
            .Count(i => i!["title"]!.GetValue<string>().Contains("понад 90 днів")).ShouldBe(1);
        (await hrbp.Read<JsonNode>(await hrbp.Get("/api/v1/notifications")))["items"]!.AsArray().Count.ShouldBe(2);
    }

    [Fact]
    public async Task Recruiting_jobs_check_the_toggle_and_do_not_run_concurrently()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        await fx.Exec($"update recruit.vacancy set opened_at = now() - interval '100 days' where id = '{vacancy}'");
        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'recruiting.candidates'");
        try
        {
            await using var scope = fx.Factory.Services.CreateAsyncScope();
            var sp = scope.ServiceProvider;
            await new VacancyAgeJob(sp.GetRequiredService<IFeatureToggles>(), sp.GetRequiredService<IRecruitingJobs>(), NullLogger<VacancyAgeJob>.Instance).Run(CancellationToken.None);
            (await fx.Sql<int>($"select count(*)::int as \"Value\" from platform.outbox_message where type = 'recruiting.vacancy-age-threshold' and payload->>'VacancyId' = '{vacancy}'")).ShouldBe(0);
            (await s.RecruiterEast.Get($"{Api}/candidates")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }
        finally { await fx.Exec("update settings.feature_toggle set enabled = true where key = 'recruiting.candidates'"); }

        await using (var scope = fx.Factory.Services.CreateAsyncScope())
        {
            var sp = scope.ServiceProvider;
            await new VacancyAgeJob(sp.GetRequiredService<IFeatureToggles>(), sp.GetRequiredService<IRecruitingJobs>(), NullLogger<VacancyAgeJob>.Instance).Run(CancellationToken.None);
        }
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from platform.outbox_message where type = 'recruiting.vacancy-age-threshold' and payload->>'VacancyId' = '{vacancy}'")).ShouldBe(2);

        foreach (var job in new[] { typeof(RecruitingSlaJob), typeof(VacancyAgeJob) })
            job.GetMethod("Run")!.GetCustomAttribute<DisableConcurrentExecutionAttribute>().ShouldNotBeNull(job.Name);
    }

    [Fact]
    public async Task Self_approval_of_a_requisition_is_still_forbidden()
    {
        var s = await Slice1Scenario.Create(fx);
        var created = await s.Hr.Read<JsonNode>(await s.Hr.Post($"{Api}/requisitions", new { staffingUnitId = s.Org.EastUnit, headcount = 1 }));
        var id = created["id"]!.GetValue<Guid>();
        (await s.Hr.Post($"{Api}/requisitions/{id}/submit")).EnsureSuccessStatusCode();

        var response = await s.Hr.Post($"{Api}/requisitions/{id}/approve");

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await response.Code()).ShouldBe("self_approval");
    }

    private async Task<int> RunSla()
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IRecruitingJobs>().NotifyOverdueApplications();
    }

    private async Task<int> RunAge()
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IRecruitingJobs>().NotifyAgedVacancies();
    }
}
