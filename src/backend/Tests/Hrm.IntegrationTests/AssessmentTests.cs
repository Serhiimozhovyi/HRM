using System.Net;
using System.Text.Json.Nodes;
using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Org.Domain;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hrm.IntegrationTests;

/// <summary>
/// Розвиток персоналу, зріз 4 (ADR-0029): модель компетенцій, оціночна сесія, анкети, анонімність відповідей і поріг, результат для HR, керівника й працівника,
/// області й однаковий 404, власне оцінювання не бачить ніхто, джоба, повідомлення, ретенція, тогл, журнал доступу fail-closed. Дані вигадані; прибирання — за id.
/// </summary>
[Collection("hrm")]
public class AssessmentTests(HrmFixture fixture) : DevelopmentHarness(fixture)
{
    private const string Root = Api + "/assessments";
    private const string Me = Api + "/me/assessments";
    private const string Secret = "Вигаданий коментар про роботу";

    private readonly List<Guid> _sessions = [];
    private readonly List<Guid> _models = [];

    // ---- Засоби ----

    private async Task<(TestUser User, ApiClient Client)> Linked(string role, ScopeKind scope, Guid? root, Person person)
    {
        var user = await fx.CreateUser(role, scope, root);
        await fx.Exec($"update access.\"user\" set employee_id = '{person.Id}' where id = '{user.Id}'");
        return (user, fx.ClientFor(user));
    }

    private async Task Run(Func<World, Task> test)
    {
        await using var w = await NewWorld();
        var was = await fx.Sql<bool>("select enabled from settings.feature_toggle where key = 'development.assessment'");
        await fx.Exec("update settings.feature_toggle set enabled = true where key = 'development.assessment'");
        try { await test(w); }
        finally
        {
            await fx.Exec($"update settings.feature_toggle set enabled = {was} where key = 'development.assessment'");
            foreach (var s in _sessions)
            {
                var subjects = (await fx.Sql<string>($"select coalesce(string_agg(id::text, ','), '') from develop.assessment_subject where session_id = '{s}'")).Split(',', StringSplitOptions.RemoveEmptyEntries);
                foreach (var id in subjects.Append(s.ToString()))
                {
                    await fx.Exec($"delete from notify.inbox_item where dedupe_key like 'development:assessment%{id}%'");
                    await fx.Exec($"delete from notify.email_outbox where dedupe_key like 'development:assessment%{id}%'");
                    await fx.Exec($"delete from platform.outbox_message where type like 'development.assessment%' and payload::text like '%{id}%'");
                }
                await fx.Exec($"delete from develop.assessment_session where id = '{s}'");
            }
            foreach (var m in _models) await fx.Exec($"delete from develop.competency_model where id = '{m}'");
        }
    }

    private static async Task<JsonNode> Ok(ApiClient client, HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await client.Read<JsonNode>(response);
    }

    private static async Task ShouldFail(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(status, text);
        (await response.Code()).ShouldBe(code, text);
        text.ShouldNotContain(Secret);
    }

    private static Guid Id(JsonNode n) => n["id"]!.GetValue<Guid>();
    private static uint V(JsonNode n) => n["version"]!.GetValue<uint>();

    private static object ModelBody(string title = "Вигадана модель", uint? version = null) => new
    {
        title, scale = new[] { "Ні", "Інколи", "Так", "Завжди", "Приклад" },
        competencies = new[] { new { category = "Загальні", title = "Вигадана компетенція А", indicators = new[] { "Ознака" } }, new { category = "Загальні", title = "Вигадана компетенція Б", indicators = Array.Empty<string>() } },
        version
    };

    private async Task<JsonNode> Model(ApiClient admin, bool activate = true)
    {
        var m = await Ok(admin, await admin.Post($"{Root}/models", ModelBody()));
        _models.Add(Id(m));
        return activate ? await Ok(admin, await admin.Post($"{Root}/models/{Id(m)}/activate", new { version = V(m) })) : m;
    }

    private async Task<JsonNode> Session(ApiClient client, Guid model, params Guid[] persons)
    {
        var s = await Ok(client, await client.Post($"{Root}/sessions", new { title = "Вигадана сесія", modelId = model, roles = new[] { "self", "manager", "peer", "report" }, endsOn = Today().AddDays(20) }));
        _sessions.Add(Id(s));
        return persons.Length == 0 ? s : await Ok(client, await client.Post($"{Root}/sessions/{Id(s)}/subjects", new { personIds = persons }));
    }

    private static Guid SubjectOf(JsonNode session, Guid person) =>
        Id(session["subjects"]!.AsArray().Single(x => x!["person"]!["personId"]!.GetValue<Guid>() == person)!);

    private static async Task<JsonNode> Raters(ApiClient client, Guid subject, params (Guid Person, string Role)[] raters)
    {
        var card = await client.GetJson($"{Root}/subjects/{subject}");
        return await Ok(client, await client.Put($"{Root}/subjects/{subject}/raters", new { raters = raters.Select(r => new { personId = r.Person, role = r.Role }), version = V(card) }));
    }

    private static async Task<JsonNode> Act(ApiClient client, Guid session, string action)
    {
        var s = await client.GetJson($"{Root}/sessions/{session}");
        return await Ok(client, await client.Post($"{Root}/sessions/{session}/{action}", new { version = V(s) }));
    }

    private static async Task<Guid> TaskFor(ApiClient client, Guid session, Guid person)
    {
        _ = session;
        var mine = await client.GetJson(Me);
        return Id(mine["tasks"]!.AsArray().Single(t => t!["person"]!["personId"]!.GetValue<Guid>() == person)!);
    }

    private static async Task<HttpResponseMessage> Answer(ApiClient client, Guid task, int? first, int? second, string? strengths = null)
    {
        var form = await client.GetJson($"{Me}/tasks/{task}");
        var c = form["competencies"]!.AsArray().Select(x => Id(x!)).ToList();
        return await client.Post($"{Me}/answers", new
        {
            taskId = task, scores = new[] { new { competencyId = c[0], score = first }, new { competencyId = c[1], score = second } }, strengths, growth = (string?)null
        });
    }

    private async Task Deliver()
    {
        await fx.Exec("update platform.outbox_message set next_attempt_at = now() where status = 'pending' and next_attempt_at > now()");
        await fx.Drain();
    }

    private async Task RunDaily()
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IDevelopmentJobs>().RunDaily();
    }

    private static List<string> Groups(JsonNode result) => result["groups"]!.AsArray().Select(g => g!["group"]!.GetValue<string>()).ToList();

    private sealed class FailingAccessLog : Hrm.Modules.Audit.Contracts.IAccessLog
    {
        private static Hrm.Platform.Domain.AppException Down() => new("access_log_unavailable", "Журнал доступу недоступний, тому дані не показано. Спробуйте пізніше.", 503);
        public Task Record(string entityType, Guid entityId, string action, CancellationToken ct = default) => throw Down();
        public Task RecordMany(string entityType, IReadOnlyCollection<Guid> entityIds, string action, CancellationToken ct = default) => throw Down();
        public Task RecordMany(string entityType, IReadOnlyCollection<Guid> entityIds, string action, string? details, CancellationToken ct = default) => throw Down();
    }

    // ---- Моделі ----

    [Fact]
    public Task Hr_builds_its_own_model_and_a_department_scope_only_reads_it() => Run(async w =>
    {
        var draft = await Model(w.Admin, activate: false);
        draft["isSample"]!.GetValue<bool>().ShouldBeFalse();
        await ShouldFail(await w.Admin.Post($"{Root}/sessions", new { title = "Х", modelId = Id(draft), roles = new[] { "self" }, endsOn = Today() }), HttpStatusCode.UnprocessableEntity, "model_not_active");
        await ShouldFail(await w.Admin.Put($"{Root}/models/{Id(draft)}", ModelBody()), HttpStatusCode.UnprocessableEntity, "version_required");
        draft = await Ok(w.Admin, await w.Admin.Put($"{Root}/models/{Id(draft)}", ModelBody("Змінена модель", V(draft))));
        var active = await Ok(w.Admin, await w.Admin.Post($"{Root}/models/{Id(draft)}/activate", new { version = V(draft) }));
        await ShouldFail(await w.Admin.Put($"{Root}/models/{Id(active)}", ModelBody("Ще", V(active))), HttpStatusCode.Conflict, "model_locked");
        var copy = await Ok(w.Admin, await w.Admin.Post($"{Root}/models/{Id(active)}/copy"));
        _models.Add(Id(copy));
        copy["status"]!.GetValue<string>().ShouldBe("draft");
        copy["competencies"]!.AsArray().Count.ShouldBe(2);

        var hrbp = fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.Subtree, w.Dept.Id));
        (await hrbp.GetJson($"{Root}/models"))["canManage"]!.GetValue<bool>().ShouldBeFalse();
        (await hrbp.Post($"{Root}/models", ModelBody())).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await hrbp.Post($"{Root}/models/{Id(copy)}/archive", new { version = V(copy) })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await w.Manager.Get($"{Root}/models")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    });

    // ---- Повний потік ----

    [Fact]
    public Task Full_cycle_keeps_answers_anonymous_and_shows_each_role_only_its_part() => Run(async w =>
    {
        var people = new List<(Employee E, ApiClient Client, TestUser User)>();
        for (var i = 0; i < 5; i++)
        {
            var e = await NewEmployee(w);
            var (user, client) = await Account(e);
            people.Add((e, client, user));
        }
        var target = people[0];
        var boss = await NewEmployee(w, w.Other);
        var (_, manager) = await Linked("hiring_manager", ScopeKind.Subtree, w.Dept.Id, boss.Person);
        var session = await Session(w.Admin, Id(await Model(w.Admin)), target.E.Person.Id);
        var id = Id(session);
        var subject = SubjectOf(session, target.E.Person.Id);
        await Raters(w.Admin, subject, (target.E.Person.Id, "self"), (boss.Person.Id, "manager"), (people[1].E.Person.Id, "peer"), (people[2].E.Person.Id, "peer"),
            (people[3].E.Person.Id, "peer"), (people[4].E.Person.Id, "report"));

        // До запуску анкет не видно.
        (await people[1].Client.GetJson(Me))["tasks"]!.AsArray().ShouldBeEmpty();
        await Act(w.Admin, id, "activate");
        await Deliver();
        (await Count($"notify.inbox_item where user_id = '{people[1].User.Id}' and dedupe_key = 'development:assessment:{id}:requested:{people[1].User.Id}'")).ShouldBe(1);
        (await fx.Sql<string>($"select coalesce(string_agg(subject || body, ' '), '') from notify.email_outbox where dedupe_key like 'development:assessment:{id}:%'")).ShouldNotContain("Навчальний");
        (await InboxKeys(people[1].Client)).ShouldContain(k => k.StartsWith("development.assessment", StringComparison.Ordinal));

        // Чужа анкета й неіснуюча — однаковий 404; неповна й хибна оцінка — 422.
        var first = await TaskFor(people[1].Client, id, target.E.Person.Id);
        await ShouldFail(await people[2].Client.Get($"{Me}/tasks/{first}"), HttpStatusCode.NotFound, "assessment_not_found");
        await ShouldFail(await people[2].Client.Get($"{Me}/tasks/{Guid.NewGuid()}"), HttpStatusCode.NotFound, "assessment_not_found");
        await ShouldFail(await people[2].Client.Post($"{Me}/answers", new { taskId = first, scores = Array.Empty<object>() }), HttpStatusCode.NotFound, "assessment_not_found");
        await ShouldFail(await people[1].Client.Post($"{Me}/answers", new { taskId = first, scores = Array.Empty<object>() }), HttpStatusCode.UnprocessableEntity, "assessment_scores_incomplete");
        await ShouldFail(await Answer(people[1].Client, first, 6, 1), HttpStatusCode.UnprocessableEntity, "assessment_score_invalid");

        for (var i = 1; i <= 4; i++)
            (await Answer(people[i].Client, await TaskFor(people[i].Client, id, target.E.Person.Id), i, 3, $"{Secret} {i}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Answer(target.Client, await TaskFor(target.Client, id, target.E.Person.Id), 5, 5)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Answer(manager, await TaskFor(manager, id, target.E.Person.Id), 4, null, "Іменний коментар")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await ShouldFail(await Answer(people[1].Client, first, 1, 1), HttpStatusCode.Conflict, "assessment_answered");
        await ShouldFail(await people[1].Client.Post($"{Me}/decline", new { taskId = first }), HttpStatusCode.Conflict, "assessment_answered");

        // У БД: шифр без людини; журнал змін відповідей і оцінювачів не має.
        (await Count($"develop.assessment_answer_queue where subject_id = '{subject}'")).ShouldBe(6);
        (await Count($"develop.assessment_answer_queue where subject_id = '{subject}' and payload like '%Вигадан%'")).ShouldBe(0);
        (await Count($"audit.change_log where entity_id = '{subject}' or entity_id in (select id from develop.assessment_rater where subject_id = '{subject}') or entity_id in (select id from develop.assessment_answer_queue where subject_id = '{subject}')")).ShouldBe(0);

        // До завершення результату немає ні в кого; хто відповів, HR прибрати не може.
        var card = await w.Admin.GetJson($"{Root}/subjects/{subject}");
        card["result"].ShouldBeNull();
        card["comments"].ShouldBeNull();
        card["progress"]!["submitted"]!.GetValue<int>().ShouldBe(6);
        await ShouldFail(await w.Admin.Put($"{Root}/subjects/{subject}/raters", new { raters = new[] { new { personId = target.E.Person.Id, role = "self" } }, version = V(card) }), HttpStatusCode.Conflict,
            "assessment_rater_locked");
        (await manager.GetJson($"{Root}/team"))["items"]!.AsArray().ShouldBeEmpty();
        await ShouldFail(await manager.Get($"{Root}/team/{subject}"), HttpStatusCode.NotFound, "assessment_not_found");

        var before = await fx.Sql<string>($"select string_agg(id::text, ',') from develop.assessment_answer_queue where subject_id = '{subject}'");
        await Act(w.Admin, id, "close");
        (await Count($"develop.assessment_answer_queue where subject_id = '{subject}'")).ShouldBe(0);
        (await Count($"develop.assessment_answer where subject_id = '{subject}' and not id = any(string_to_array('{before}', ',')::uuid[])")).ShouldBe(6);

        // Підлеглий один: група лише разом з колегами. (1+2+3+4)/4 = 2,5 і 3; керівник — 4 за першою.
        card = await w.Admin.GetJson($"{Root}/subjects/{subject}");
        Groups(card["result"]!).ShouldBe(["self", "manager", "colleagues"]);
        var a = card["result"]!["competencies"]![0]!;
        a["scores"]!.AsArray().Select(s => s!["score"]!.GetValue<decimal>()).ShouldBe([5m, 4m, 2.5m]);
        a["overall"]!.GetValue<decimal>().ShouldBe(3.25m);
        card["comments"]!["strengths"]!.AsArray().Count.ShouldBe(4);
        card["comments"]!["named"]!.AsArray().Single()!["role"]!.GetValue<string>().ShouldBe("manager");
        (await Count($"audit.access_log where entity_type = 'develop.assessment_subject' and entity_id = '{subject}' and action = 'assessment_view' and user_id = '{w.AdminUser.Id}'")).ShouldBeGreaterThan(0);

        // Керівник: оцінки без коментарів і оцінювачів. Чужий керівник — 404.
        var team = await manager.GetJson($"{Root}/team/{subject}");
        Groups(team["result"]!).ShouldContain("colleagues");
        team.ToJsonString().ShouldNotContain(Secret);
        (await manager.GetJson($"{Root}/team"))["items"]!.AsArray().Select(i => Id(i!)).ShouldBe([subject]);
        await ShouldFail(await w.ForeignManager.Get($"{Root}/team/{subject}"), HttpStatusCode.NotFound, "assessment_not_found");

        // Працівник бачить результат лише після відкриття; висновок обов'язковий.
        await ShouldFail(await target.Client.Get($"{Me}/results/{subject}"), HttpStatusCode.NotFound, "assessment_not_found");
        await ShouldFail(await w.Admin.Post($"{Root}/subjects/{subject}/release", new { version = V(card) }), HttpStatusCode.UnprocessableEntity, "conclusion_required");
        card = await Ok(w.Admin, await w.Admin.Put($"{Root}/subjects/{subject}/conclusion", new { conclusion = "Вигаданий висновок", version = V(card) }));
        (await Count($"develop.assessment_subject where id = '{subject}' and conclusion like '%Вигадан%'")).ShouldBe(0);
        await ShouldFail(await w.Admin.Post($"{Root}/subjects/{subject}/release", new { version = V(card) - 1 }), HttpStatusCode.Conflict, "concurrency");
        card = await Ok(w.Admin, await w.Admin.Post($"{Root}/subjects/{subject}/release", new { version = V(card) }));
        await ShouldFail(await w.Admin.Put($"{Root}/subjects/{subject}/conclusion", new { conclusion = "Інший", version = V(card) }), HttpStatusCode.Conflict, "assessment_released");
        await Deliver();
        (await Count($"notify.inbox_item where user_id = '{target.User.Id}' and dedupe_key = 'development:assessment-result:{subject}'")).ShouldBe(1);
        var mine = await target.Client.GetJson($"{Me}/results/{subject}");
        mine["conclusion"]!.GetValue<string>().ShouldBe("Вигаданий висновок");
        mine.ToJsonString().ShouldNotContain(Secret);
        await ShouldFail(await people[1].Client.Get($"{Me}/results/{subject}"), HttpStatusCode.NotFound, "assessment_not_found");
    });

    [Fact]
    public Task Two_peers_are_not_enough_to_show_scores_or_comments() => Run(async w =>
    {
        var target = await NewEmployee(w);
        var peers = new List<(Employee E, ApiClient Client)>();
        for (var i = 0; i < 3; i++)
        {
            var e = await NewEmployee(w);
            peers.Add((e, (await Account(e)).Client));
        }
        var session = await Session(w.Admin, Id(await Model(w.Admin)), target.Person.Id);
        var subject = SubjectOf(session, target.Person.Id);
        await Raters(w.Admin, subject, peers.Select(p => (p.E.Person.Id, "peer")).ToArray());
        await Act(w.Admin, Id(session), "activate");
        for (var i = 0; i < 2; i++) (await Answer(peers[i].Client, await TaskFor(peers[i].Client, Id(session), target.Person.Id), 4, 4, Secret)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await peers[2].Client.Post($"{Me}/decline", new { taskId = await TaskFor(peers[2].Client, Id(session), target.Person.Id) })).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await Act(w.Admin, Id(session), "close");
        var card = await w.Admin.GetJson($"{Root}/subjects/{subject}");
        card["result"]!["withheld"]!.GetValue<bool>().ShouldBeTrue();
        Groups(card["result"]!).ShouldBeEmpty();
        card["result"]!["average"].ShouldBeNull();
        card.ToJsonString().ShouldNotContain(Secret);
        card["progress"]!["declined"]!.GetValue<int>().ShouldBe(1);
        (await Count($"develop.assessment_subject where id = '{subject}' and overall is not null")).ShouldBe(0);
    });

    [Fact]
    public Task A_viewer_who_answered_anonymously_needs_one_more_answer() => Run(async w =>
    {
        var target = await NewEmployee(w);
        var hrPerson = await NewEmployee(w);
        var (_, hr) = await Linked("hrbp", ScopeKind.Subtree, w.Dept.Id, hrPerson.Person);
        var others = new List<(Employee E, ApiClient Client)>();
        for (var i = 0; i < 2; i++)
        {
            var e = await NewEmployee(w);
            others.Add((e, (await Account(e)).Client));
        }
        var session = await Session(w.Admin, Id(await Model(w.Admin)), target.Person.Id);
        var subject = SubjectOf(session, target.Person.Id);
        await Raters(w.Admin, subject, [.. others.Select(o => (o.E.Person.Id, "peer")), (hrPerson.Person.Id, "peer")]);
        await Act(w.Admin, Id(session), "activate");
        foreach (var c in others.Select(o => o.Client).Append(hr)) (await Answer(c, await TaskFor(c, Id(session), target.Person.Id), 4, 4, Secret)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await Act(w.Admin, Id(session), "close");

        // Три відповіді: решті HR досить, а той, хто знає свою, відняв би її від середнього й дізнався дві інші.
        Groups((await w.Admin.GetJson($"{Root}/subjects/{subject}"))["result"]!).ShouldBe(["peer"]);
        var card = await hr.GetJson($"{Root}/subjects/{subject}");
        Groups(card["result"]!).ShouldBeEmpty();
        card["result"]!["average"].ShouldBeNull();
        card.ToJsonString().ShouldNotContain(Secret);
    });

    [Fact]
    public Task A_failed_save_reopens_the_form_and_the_answer_can_be_sent_again() => Run(async w =>
    {
        var target = await NewEmployee(w);
        var peer = await NewEmployee(w);
        var (_, client) = await Account(peer);
        var session = await Session(w.Admin, Id(await Model(w.Admin)), target.Person.Id);
        var subject = SubjectOf(session, target.Person.Id);
        await Raters(w.Admin, subject, (peer.Person.Id, "peer"));
        await Act(w.Admin, Id(session), "activate");
        var task = await TaskFor(client, Id(session), target.Person.Id);
        await fx.Exec($"alter table develop.assessment_answer_queue add constraint test_fail check (subject_id <> '{subject}')");
        try
        {
            await ShouldFail(await Answer(client, task, 4, 4), HttpStatusCode.ServiceUnavailable, "assessment_not_saved");
        }
        finally { await fx.Exec("alter table develop.assessment_answer_queue drop constraint test_fail"); }
        (await fx.Sql<string>($"select status from develop.assessment_rater where id = '{task}'")).ShouldBe("invited");
        (await Answer(client, task, 4, 4)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Count($"develop.assessment_answer_queue where subject_id = '{subject}'")).ShouldBe(1);
    });

    // ---- Права ----

    [Fact]
    public Task Nobody_manages_or_reads_their_own_assessment_and_foreign_areas_look_missing() => Run(async w =>
    {
        var hrPerson = await NewEmployee(w);
        var (hrUser, hr) = await Linked("hrbp", ScopeKind.Subtree, w.Dept.Id, hrPerson.Person);
        var other = await NewEmployee(w);
        var foreign = await NewEmployee(w, w.Other);
        var model = Id(await Model(w.Admin));
        var session = await Session(w.Admin, model, hrPerson.Person.Id, other.Person.Id, foreign.Person.Id);
        var id = Id(session);
        var own = SubjectOf(session, hrPerson.Person.Id);
        var outside = SubjectOf(session, foreign.Person.Id);

        // HRBP області бачить сесію без себе й без чужої області; змінювати чужу сесію — 403.
        var seen = await hr.GetJson($"{Root}/sessions/{id}");
        seen["subjects"]!.AsArray().Select(x => Id(x!)).ShouldBe([SubjectOf(session, other.Person.Id)]);
        seen["canManage"]!.GetValue<bool>().ShouldBeFalse();
        (await hr.Post($"{Root}/sessions/{id}/cancel", new { version = V(seen) })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        foreach (var hidden in new[] { own, outside, Guid.NewGuid() })
        {
            await ShouldFail(await hr.Get($"{Root}/subjects/{hidden}"), HttpStatusCode.NotFound, "assessment_not_found");
            await ShouldFail(await hr.Get($"{Root}/subjects/{hidden}/rater-options"), HttpStatusCode.NotFound, "assessment_not_found");
            await ShouldFail(await hr.Put($"{Root}/subjects/{hidden}/raters", new { raters = Array.Empty<object>(), version = 1u }), HttpStatusCode.NotFound, "assessment_not_found");
            await ShouldFail(await hr.Put($"{Root}/subjects/{hidden}/conclusion", new { conclusion = "Х", version = 1u }), HttpStatusCode.NotFound, "assessment_not_found");
            await ShouldFail(await hr.Post($"{Root}/subjects/{hidden}/release", new { version = 1u }), HttpStatusCode.NotFound, "assessment_not_found");
            await ShouldFail(await hr.Post($"{Root}/subjects/{hidden}/remove", new { version = 1u }), HttpStatusCode.NotFound, "assessment_not_found");
        }

        // Вибір людей: лише область і без себе.
        var pick = (await hr.GetJson($"{Root}/people?departmentId={w.Dept.Id}"))["items"]!.AsArray().Select(p => p!["personId"]!.GetValue<Guid>()).ToList();
        pick.ShouldContain(other.Person.Id);
        pick.ShouldNotContain(hrPerson.Person.Id);
        await ShouldFail(await hr.Get($"{Root}/people?departmentId={w.Other.Id}"), HttpStatusCode.NotFound, "department_not_found");
        await ShouldFail(await hr.Get($"{Root}/people?q=На"), HttpStatusCode.UnprocessableEntity, "validation");
        (await hr.GetJson($"{Root}/people?q={Uri.EscapeDataString(foreign.Person.LastName)}"))["items"]!.AsArray().ShouldBeEmpty();
        (await hr.GetJson($"{Root}/departments"))["items"]!.AsArray().Select(d => Id(d!)).ShouldBe([w.Dept.Id]);

        // Власна сесія HRBP: додати себе чи людину поза областю не можна, оцінювача поза областю — теж.
        var mine = await Session(hr, model, other.Person.Id);
        foreach (var p in new[] { hrPerson.Person.Id, foreign.Person.Id, Guid.NewGuid() })
            await ShouldFail(await hr.Post($"{Root}/sessions/{Id(mine)}/subjects", new { personIds = new[] { p } }), HttpStatusCode.NotFound, "person_not_found");
        var subject = SubjectOf(mine, other.Person.Id);
        var card = await hr.GetJson($"{Root}/subjects/{subject}");
        await ShouldFail(await hr.Put($"{Root}/subjects/{subject}/raters", new { raters = new[] { new { personId = foreign.Person.Id, role = "peer" } }, version = V(card) }), HttpStatusCode.NotFound, "person_not_found");
        await ShouldFail(await hr.Put($"{Root}/subjects/{subject}/raters", new { raters = new[] { new { personId = hrPerson.Person.Id, role = "self" } }, version = V(card) }), HttpStatusCode.UnprocessableEntity,
            "assessment_raters_invalid");

        // Сесія лише з HRBP самим або лише з чужою областю — ніби її немає.
        var ownOnly = await Session(w.Admin, model, hrPerson.Person.Id);
        await ShouldFail(await hr.Get($"{Root}/sessions/{Id(ownOnly)}"), HttpStatusCode.NotFound, "assessment_session_not_found");
        (await hr.GetJson($"{Root}/sessions"))["items"]!.AsArray().Select(s => Id(s!)).ShouldNotContain(Id(ownOnly));
        await ShouldFail(await hr.Post($"{Root}/sessions/{Id(ownOnly)}/cancel", new { version = 1u }), HttpStatusCode.NotFound, "assessment_session_not_found");

        // Без дозволу — 403; без зв'язку з особою керівник не бачить нічого.
        (await fx.ClientFor(await fx.CreateUser("employee", ScopeKind.Own, null)).Get($"{Root}/sessions")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await w.Manager.Get($"{Root}/sessions")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await w.Admin.Get($"{Root}/team")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        await fx.Exec($"update develop.assessment_session set status = 'closed', closed_at = now(), min_group = 3 where id = '{id}'");
        (await w.Manager.GetJson($"{Root}/team"))["items"]!.AsArray().ShouldBeEmpty();
        await ShouldFail(await w.Manager.Get($"{Root}/team/{own}"), HttpStatusCode.NotFound, "assessment_not_found");
        var (_, selfManager) = await Linked("hiring_manager", ScopeKind.Subtree, w.Dept.Id, other.Person);
        (await selfManager.GetJson($"{Root}/team"))["items"]!.AsArray().Select(i => Id(i!)).ShouldBe([own]);
        _ = hrUser;
    });

    [Fact]
    public Task Reads_answer_503_without_data_when_the_access_log_fails_and_404_with_the_toggle_off() => Run(async w =>
    {
        var e = await NewEmployee(w);
        var session = await Session(w.Admin, Id(await Model(w.Admin)), e.Person.Id);
        var subject = SubjectOf(session, e.Person.Id);
        var boss = await NewEmployee(w, w.Other);
        var (managerUser, _) = await Linked("hiring_manager", ScopeKind.Subtree, w.Dept.Id, boss.Person);
        await fx.Exec($"update develop.assessment_session set status = 'closed', closed_at = now(), min_group = 3 where id = '{Id(session)}'");
        var version = V(await w.Admin.GetJson($"{Root}/subjects/{subject}"));
        using var failing = fx.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
        {
            services.RemoveAll<Hrm.Modules.Audit.Contracts.IAccessLog>();
            services.AddScoped<Hrm.Modules.Audit.Contracts.IAccessLog, FailingAccessLog>();
        }));
        var admin = HrmFixture.ClientOn(failing, w.AdminUser);
        var manager = HrmFixture.ClientOn(failing, managerUser);
        await ShouldFail(await admin.Get($"{Root}/subjects/{subject}"), HttpStatusCode.ServiceUnavailable, "access_log_unavailable");
        await ShouldFail(await admin.Put($"{Root}/subjects/{subject}/conclusion", new { conclusion = "Х", version }), HttpStatusCode.ServiceUnavailable, "access_log_unavailable");
        (await Count($"develop.assessment_subject where id = '{subject}' and conclusion <> ''")).ShouldBe(0);
        await ShouldFail(await manager.Get($"{Root}/team"), HttpStatusCode.ServiceUnavailable, "access_log_unavailable");
        await ShouldFail(await manager.Get($"{Root}/team/{subject}"), HttpStatusCode.ServiceUnavailable, "access_log_unavailable");
        await WithToggleOff("development.assessment", async () =>
        {
            foreach (var path in new[] { $"{Root}/sessions", $"{Root}/models", $"{Root}/subjects/{subject}", Me })
                (await w.Admin.Get(path)).StatusCode.ShouldBe(HttpStatusCode.NotFound, path);
        });
    });

    // ---- Зміни, скасування, джоба ----

    [Fact]
    public Task Activation_needs_people_and_raters_and_cancel_deletes_the_answers() => Run(async w =>
    {
        var e = await NewEmployee(w);
        var (user, client) = await Account(e);
        var session = await Session(w.Admin, Id(await Model(w.Admin)));
        await ShouldFail(await w.Admin.Post($"{Root}/sessions/{Id(session)}/activate", new { version = V(session) }), HttpStatusCode.UnprocessableEntity, "assessment_empty");
        session = await Ok(w.Admin, await w.Admin.Post($"{Root}/sessions/{Id(session)}/subjects", new { personIds = new[] { e.Person.Id } }));
        var subject = SubjectOf(session, e.Person.Id);
        await Raters(w.Admin, subject);
        await ShouldFail(await w.Admin.Post($"{Root}/sessions/{Id(session)}/activate", new { version = V(await w.Admin.GetJson($"{Root}/sessions/{Id(session)}")) }), HttpStatusCode.UnprocessableEntity,
            "assessment_raters_missing");
        await Raters(w.Admin, subject, (e.Person.Id, "self"));
        await Act(w.Admin, Id(session), "activate");
        await Deliver();
        await ShouldFail(await client.Post($"{Me}/decline", new { taskId = await TaskFor(client, Id(session), e.Person.Id) }), HttpStatusCode.UnprocessableEntity, "assessment_self_decline");
        (await Answer(client, await TaskFor(client, Id(session), e.Person.Id), 3, 3)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Count($"notify.inbox_item where user_id = '{user.Id}' and dedupe_key like 'development:assessment:{Id(session)}:%'")).ShouldBe(1);
        await Act(w.Admin, Id(session), "cancel");
        await Deliver();
        (await Count($"develop.assessment_answer_queue where subject_id = '{subject}'")).ShouldBe(0);
        (await Count($"notify.inbox_item where dedupe_key like 'development:assessment:{Id(session)}:%'")).ShouldBe(0);
        (await client.GetJson(Me))["tasks"]!.AsArray().ShouldBeEmpty();
    });

    [Fact]
    public Task Daily_job_drops_dismissed_people_reminds_once_closes_after_the_end_and_purges_old_sessions() => Run(async w =>
    {
        var target = await NewEmployee(w);
        var gone = await NewEmployee(w);
        var peer = await NewEmployee(w);
        var (peerUser, peerClient) = await Account(peer);
        var session = await Session(w.Admin, Id(await Model(w.Admin)), target.Person.Id, gone.Person.Id);
        var id = Id(session);
        var subject = SubjectOf(session, target.Person.Id);
        await Raters(w.Admin, subject, (peer.Person.Id, "peer"), (gone.Person.Id, "peer"));
        await Act(w.Admin, id, "activate");
        await fx.Exec($"update org.employment set end_date = '{Today().AddDays(-1):yyyy-MM-dd}' where person_id = '{gone.Person.Id}'");
        await fx.Exec($"update develop.assessment_session set ends_on = '{Today().AddDays(1):yyyy-MM-dd}' where id = '{id}'");
        await RunDaily();
        await RunDaily();
        await Deliver();
        (await Count($"develop.assessment_subject where session_id = '{id}'")).ShouldBe(1);
        (await Count($"develop.assessment_rater where subject_id = '{subject}'")).ShouldBe(1);
        (await Count($"notify.inbox_item where user_id = '{peerUser.Id}' and dedupe_key like 'development:assessment:{id}:due:%'")).ShouldBe(1);

        var task = await TaskFor(peerClient, id, target.Person.Id);
        await fx.Exec($"update develop.assessment_session set ends_on = '{Today().AddDays(-1):yyyy-MM-dd}' where id = '{id}'");
        await RunDaily();
        (await fx.Sql<string>($"select status from develop.assessment_session where id = '{id}'")).ShouldBe("closed");
        await ShouldFail(await peerClient.Get($"{Me}/tasks/{task}"), HttpStatusCode.Conflict, "assessment_closed");
        await ShouldFail(await peerClient.Post($"{Me}/decline", new { taskId = task }), HttpStatusCode.Conflict, "assessment_closed");

        await fx.Exec($"update develop.assessment_session set closed_at = now() - interval '4 years' where id = '{id}'");
        await using (var scope = fx.Factory.Services.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<IDevelopmentJobs>().RunRetention();
        await Deliver();
        (await Count($"develop.assessment_session where id = '{id}'")).ShouldBe(0);
        (await Count($"notify.inbox_item where dedupe_key like 'development:assessment:{id}:%'")).ShouldBe(0);
    });

    [Fact]
    public Task Parallel_answers_to_one_form_save_exactly_one() => Run(async w =>
    {
        var target = await NewEmployee(w);
        var peer = await NewEmployee(w);
        var (_, client) = await Account(peer);
        var session = await Session(w.Admin, Id(await Model(w.Admin)), target.Person.Id);
        var subject = SubjectOf(session, target.Person.Id);
        await Raters(w.Admin, subject, (peer.Person.Id, "peer"));
        await Act(w.Admin, Id(session), "activate");
        var task = await TaskFor(client, Id(session), target.Person.Id);
        await client.EnsureAntiforgery();
        var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Answer(client, task, 4, 4)));
        answers.Count(r => r.StatusCode == HttpStatusCode.NoContent).ShouldBe(1);
        answers.Where(r => r.StatusCode != HttpStatusCode.NoContent).ShouldAllBe(r => r.StatusCode == HttpStatusCode.Conflict);
        (await Count($"develop.assessment_answer_queue where subject_id = '{subject}'")).ShouldBe(1);
    });

    [Fact]
    public Task Reserve_list_shows_the_last_score_only_with_an_assessment_permission_and_the_toggle() => Run(async w =>
    {
        var e = await NewEmployee(w);
        var session = await Session(w.Admin, Id(await Model(w.Admin)), e.Person.Id);
        await fx.Exec($"update develop.assessment_subject set overall = 3.5 where session_id = '{Id(session)}'");
        const string Reserve = Api + "/reserve";
        var lead = await w.Org.Position("Вигадана ключова посада");
        await w.Org.Unit(w.Dept, lead, 1m);
        var key = Id(await Ok(w.Admin, await w.Admin.Post($"{Reserve}/key-positions", new { positionId = lead.Id, departmentId = w.Dept.Id, note = "Вигадана посада" })));
        try
        {
            await Ok(w.Admin, await w.Admin.Post($"{Reserve}/nominations", new { keyPositionId = key, personId = e.Person.Id, readiness = "one_year", justification = "Вигадане обґрунтування" }));
            async Task<JsonNode?> Score() => (await w.Admin.GetJson($"{Reserve}/key-positions/{key}"))["successorList"]!.AsArray().Single()!["assessment"];
            var rater = await NewEmployee(w);
            await Raters(w.Admin, SubjectOf(session, e.Person.Id), (rater.Person.Id, "peer"));
            (await Score()).ShouldBeNull();
            await fx.Exec($"update develop.assessment_session set status = 'closed', closed_at = now(), min_group = 3 where id = '{Id(session)}'");
            (await Score())!["average"]!.GetValue<decimal>().ShouldBe(3.5m);

            // Людина перейшла: область перевіряється за підрозділом оцінки, а не номінації, як і в картці результату.
            var hrbp = fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.Subtree, w.Dept.Id));
            async Task<JsonNode?> Seen(ApiClient c) => (await c.GetJson($"{Reserve}/key-positions/{key}"))["successorList"]!.AsArray().Single()!["assessment"];
            (await Seen(hrbp)).ShouldNotBeNull();
            await fx.Exec($"update develop.assessment_subject set department_id = '{w.Other.Id}' where session_id = '{Id(session)}'");
            (await Seen(hrbp)).ShouldBeNull();
            await fx.Exec($"update develop.assessment_subject set department_id = '{w.Dept.Id}' where session_id = '{Id(session)}'");

            // Глядач сам відповів анонімно: загальної оцінки не бачить.
            var (_, raterHr) = await Linked("hrbp", ScopeKind.Subtree, w.Dept.Id, rater.Person);
            (await Seen(raterHr)).ShouldNotBeNull();
            await fx.Exec($"update develop.assessment_rater set status = 'submitted' where person_id = '{rater.Person.Id}'");
            (await Seen(raterHr)).ShouldBeNull();
            await WithToggleOff("development.assessment", async () => (await Score()).ShouldBeNull());
            await fx.Exec("delete from access.role_permission where permission_code = 'development.assessment.manage' and role_id = (select id from access.role where code = 'learning_admin')");
            try
            {
                var other = fx.ClientFor(await fx.CreateUser("learning_admin", ScopeKind.All, null));
                (await other.GetJson($"{Reserve}/key-positions/{key}"))["successorList"]!.AsArray().Single()!["assessment"].ShouldBeNull();
            }
            finally
            {
                await fx.Exec("insert into access.role_permission (role_id, permission_code) select id, 'development.assessment.manage' from access.role where code = 'learning_admin' on conflict do nothing");
            }
        }
        finally
        {
            await fx.Exec($"delete from develop.nomination where key_position_id = '{key}'");
            await fx.Exec($"delete from develop.key_position where id = '{key}'");
        }
    });
}
