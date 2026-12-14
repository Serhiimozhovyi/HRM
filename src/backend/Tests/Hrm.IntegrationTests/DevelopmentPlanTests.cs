using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Org.Domain;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hrm.IntegrationTests;

/// <summary>
/// Розвиток персоналу, зріз 2, PR 3: ІПР — чернетка, зміст, активація, ознайомлення й повторне ознайомлення, перегляди (хто провів, стає власником),
/// закриття; дії курсу й програми через призначення й записи PR 1; <c>/me/idp</c>; власного плану не веде ніхто; fail-closed без зв'язку з особою; область —
/// однаковий 404; вхідні й повідомлення; ретенція; тогли й дозволи; ідемпотентність; журнал доступу fail-closed. Перевірки — за власними особами й планами
/// тесту; прибирання — за id. Дані вигадані.
/// </summary>
[Collection("hrm")]
public class DevelopmentPlanTests(HrmFixture fixture) : DevelopmentHarness(fixture)
{
    private const string Idps = Api + "/idps";
    private const string Me = Api + "/me/idp";

    private readonly List<Guid> _persons = [];
    private readonly List<Guid> _keyPositions = [];

    /// <summary>Світ ІПР: керівник (hiring_manager в області підрозділу) і HRBP — обидва пов'язані з особами з чужого підрозділу.</summary>
    private sealed record PlanWorld(World W, TestUser ManagerUser, ApiClient Manager, TestUser HrbpUser, ApiClient Hrbp) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => W.DisposeAsync();
    }

    private async Task<PlanWorld> NewPlanWorld()
    {
        var w = await NewWorld();
        var (managerUser, manager) = await Linked("hiring_manager", ScopeKind.Subtree, w.Dept.Id, (await Staff(w, w.Other)).Person);
        var (hrbpUser, hrbp) = await Linked("hrbp", ScopeKind.Subtree, w.Dept.Id, (await Staff(w, w.Other)).Person);
        return new PlanWorld(w, managerUser, manager, hrbpUser, hrbp);
    }

    private async Task<Employee> Staff(World w, Department? dept = null)
    {
        var e = await NewEmployee(w, dept);
        _persons.Add(e.Person.Id);
        return e;
    }

    /// <summary>Користувач з роллю й зв'язком з особою: employee_id задається до першого запиту (кеш користувача).</summary>
    private async Task<(TestUser User, ApiClient Client)> Linked(string role, ScopeKind scope, Guid? root, Person? person)
    {
        var user = await fx.CreateUser(role, scope, root);
        if (person is not null) await fx.Exec($"update access.\"user\" set employee_id = '{person.Id}' where id = '{user.Id}'");
        return (user, fx.ClientFor(user));
    }

    private static object NewPlanBody(Guid personId, string title = "Вигаданий план розвитку", Guid? nominationId = null) =>
        new { personId, title, periodFrom = Today(), periodTo = Today().AddMonths(6), nominationId };

    private static async Task<JsonNode> Create(ApiClient client, Guid personId, string title = "Вигаданий план розвитку", Guid? nominationId = null)
    {
        var response = await client.Post(Idps, NewPlanBody(personId, title, nominationId));
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await client.Read<JsonNode>(response);
    }

    private static object Todo(string title, Guid? id = null) => new { id, kind = "task", title };

    private static object Course(Guid courseId, Guid? id = null) => new { id, kind = "course", courseId };

    private static object Goal(string title, Guid? id = null, params object[] actions) => new { id, title, actions };

    private static Task<HttpResponseMessage> Put(ApiClient client, JsonNode plan, IEnumerable<object> goals, string? title = null) =>
        client.Put($"{Idps}/{plan["id"]}", new
        {
            title = title ?? plan["title"]!.GetValue<string>(), periodFrom = plan["periodFrom"]!.GetValue<string>(), periodTo = plan["periodTo"]!.GetValue<string>(), goals,
            version = plan["version"]!.GetValue<uint>()
        });

    private static async Task<JsonNode> Ok(ApiClient client, HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await client.Read<JsonNode>(response);
    }

    /// <summary>Чернетка з однією ціллю й двома завданнями, активована.</summary>
    private static async Task<JsonNode> Active(ApiClient client, Guid personId, string title = "Вигаданий план розвитку")
    {
        var plan = await Create(client, personId, title);
        plan = await Ok(client, await Put(client, plan, [Goal("Вигадана ціль", null, Todo("Вигадане завдання"), new { kind = "mentoring", title = "Вигадане наставництво" })]));
        return await Ok(client, await client.Post($"{Idps}/{plan["id"]}/activate", new { version = plan["version"]!.GetValue<uint>() }));
    }

    private static async Task ShouldFail(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(status, text);
        (await response.Code()).ShouldBe(code, text);
    }

    private static List<Guid> Ids(JsonNode page) => page["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()).ToList();

    private static List<JsonNode> Actions(JsonNode plan) => plan["goals"]!.AsArray().SelectMany(g => g!["actions"]!.AsArray()).Select(a => a!).ToList();

    private static uint V(JsonNode plan) => plan["version"]!.GetValue<uint>();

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

    /// <summary>
    /// Прибирання за власними id тесту: плани осіб тесту (з цілями, діями, переглядами), їхні повідомлення, листи й події (<c>development:idp:{id}:…</c>),
    /// призначення й записи на програми цих осіб з повідомленнями про них, ключові посади й номінації.
    /// </summary>
    private async Task Cleanup()
    {
        foreach (var p in _persons)
        {
            var plans = await Ids($"select id from develop.idp where person_id = '{p}'");
            foreach (var id in plans)
            {
                await fx.Exec($"delete from notify.inbox_item where dedupe_key like 'development:idp:{id}:%'");
                await fx.Exec($"delete from notify.email_outbox where dedupe_key like 'development:idp:{id}:%'");
                await fx.Exec($"delete from platform.outbox_message where type like 'development.%' and payload::text like '%{id}%'");
            }
            await fx.Exec($"delete from develop.idp where person_id = '{p}'");
            foreach (var id in await Ids($"select id from develop.assignment where person_id = '{p}'"))
            {
                await fx.Exec($"delete from notify.inbox_item where dedupe_key like 'development:{id}:%'");
                await fx.Exec($"delete from notify.email_outbox where dedupe_key like 'development:{id}:%'");
                await fx.Exec($"delete from platform.outbox_message where type like 'development.%' and payload::text like '%{id}%'");
            }
            foreach (var id in await Ids($"select id from develop.program_enrolment where person_id = '{p}'"))
            {
                await fx.Exec($"delete from notify.inbox_item where dedupe_key = 'development:program:{id}'");
                await fx.Exec($"delete from notify.email_outbox where dedupe_key = 'development:program:{id}'");
                await fx.Exec($"delete from platform.outbox_message where type like 'development.%' and payload::text like '%{id}%'");
            }
            await fx.Exec($"delete from develop.reminder_step where assignment_id in (select id from develop.assignment where person_id = '{p}')");
            await fx.Exec($"delete from develop.assignment where person_id = '{p}'");
            await fx.Exec($"delete from develop.program_enrolment where person_id = '{p}'");
        }
        foreach (var id in _keyPositions)
        {
            await fx.Exec($"delete from develop.nomination where key_position_id = '{id}'");
            await fx.Exec($"delete from develop.key_position where id = '{id}'");
        }
    }

    private async Task<List<Guid>> Ids(string select) =>
        (await fx.Sql<string>($"select coalesce(string_agg(id::text, ','), '') from ({select}) x")).Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse).ToList();

    /// <summary>Тогл на час дії (upsert) і відновлення попереднього стану, зокрема відсутнього рядка.</summary>
    private async Task WithToggle(string key, bool enabled, Func<Task> action)
    {
        var present = await Count($"settings.feature_toggle where key = '{key}'") > 0;
        var was = present && await fx.Sql<bool>($"select enabled from settings.feature_toggle where key = '{key}'");
        await fx.Exec($"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (gen_random_uuid(), '{key}', '—', '{key}', 'test', {enabled}, now()) " +
                      $"on conflict (key) do update set enabled = excluded.enabled");
        try { await action(); }
        finally
        {
            await fx.Exec(present ? $"update settings.feature_toggle set enabled = {was} where key = '{key}'" : $"delete from settings.feature_toggle where key = '{key}'");
        }
    }

    /// <summary>Налаштування на час дії й відновлення (і відсутнього рядка): міграційним значенням не довіряємо.</summary>
    private async Task WithSettings(IReadOnlyDictionary<string, string> values, Func<Task> action)
    {
        var old = new Dictionary<string, (bool Exists, string? Value)>();
        foreach (var (key, value) in values)
        {
            var exists = await fx.Sql<int>($"select count(*)::int from settings.setting where key = '{key}'") > 0;
            old[key] = (exists, exists ? await fx.Sql<string>($"select value from settings.setting where key = '{key}'") : null);
            await fx.Exec($"insert into settings.setting (id, key, value, created_at) values (gen_random_uuid(), '{key}', '{value}', now()) on conflict (key) do update set value = excluded.value");
        }
        try { await action(); }
        finally
        {
            foreach (var (key, (exists, value)) in old)
                await fx.Exec(exists ? $"update settings.setting set value = '{value}' where key = '{key}'" : $"delete from settings.setting where key = '{key}'");
        }
    }

    private static readonly Dictionary<string, string> Defaults = new()
    {
        ["development.idp.review-months"] = "3", ["development.idp.review-notice-days"] = "7", ["development.idp.max-goals"] = "10", ["development.idp.max-actions-per-goal"] = "10"
    };

    private sealed class FailingAccessLog : Hrm.Modules.Audit.Contracts.IAccessLog
    {
        private static Hrm.Platform.Domain.AppException Down() =>
            new("access_log_unavailable", "Журнал доступу недоступний, тому дані не показано. Спробуйте пізніше.", 503);

        public Task Record(string entityType, Guid entityId, string action, CancellationToken ct = default) => throw Down();
        public Task RecordMany(string entityType, IReadOnlyCollection<Guid> entityIds, string action, CancellationToken ct = default) => throw Down();
        public Task RecordMany(string entityType, IReadOnlyCollection<Guid> entityIds, string action, string? details, CancellationToken ct = default) => throw Down();
    }

    // ---- Потік плану ----

    [Fact]
    public async Task Create_fill_activate_acknowledge_update_reacknowledge_review_and_close()
    {
        await using var pw = await NewPlanWorld();
        try
        {
            await WithSettings(Defaults, async () =>
            {
                var e = await Staff(pw.W);
                var (_, me) = await Account(e);
                var plan = await Create(pw.Manager, e.Person.Id);
                var id = plan["id"]!.GetValue<Guid>();
                plan["status"]!.GetValue<string>().ShouldBe("draft");
                plan["isOwner"]!.GetValue<bool>().ShouldBeTrue();
                plan["warnings"]!.AsArray().Count.ShouldBe(0);
                Ids(await pw.Manager.GetJson($"{Idps}?departmentId={pw.W.Dept.Id}")).ShouldContain(id);
                // Чернетку працівник не бачить.
                var mine = await me.GetJson(Me);
                mine["linked"]!.GetValue<bool>().ShouldBeTrue();
                mine["current"].ShouldBeNull();

                await ShouldFail(await pw.Manager.Post($"{Idps}/{id}/activate"), HttpStatusCode.UnprocessableEntity, "idp_empty");
                await ShouldFail(await pw.Manager.Put($"{Idps}/{id}", new { title = "x", periodFrom = Today(), periodTo = Today().AddMonths(1), goals = Array.Empty<object>() }),
                    HttpStatusCode.UnprocessableEntity, "version_required");

                plan = await Ok(pw.Manager, await Put(pw.Manager, plan, [Goal("Вигадана ціль лідерства", null, Todo("Вигадане завдання"), new { kind = "project", title = "Вигаданий проєкт" })]));
                Actions(plan).Count.ShouldBe(2);
                var goalId = plan["goals"]![0]!["id"]!.GetValue<Guid>();
                (await fx.Sql<string>($"select title from develop.idp_goal where id = '{goalId}'")).ShouldStartWith("v1:");
                (await Count($"develop.idp_action where idp_id = '{id}' and title like 'v1:%'")).ShouldBe(2);

                plan = await Ok(pw.Manager, await pw.Manager.Post($"{Idps}/{id}/activate", new { version = V(plan) }));
                plan["status"]!.GetValue<string>().ShouldBe("active");
                plan["nextReviewOn"]!.GetValue<string>().ShouldBe(Today().AddMonths(3).ToString("yyyy-MM-dd"));
                plan["changedSinceAcknowledged"]!.GetValue<bool>().ShouldBeTrue();
                await ShouldFail(await pw.Manager.Post($"{Idps}/{id}/activate", new { version = V(plan) }), HttpStatusCode.Conflict, "idp_status_invalid");

                mine = await me.GetJson(Me);
                mine["current"]!["id"]!.GetValue<Guid>().ShouldBe(id);
                mine["current"]!["changedSinceAcknowledged"]!.GetValue<bool>().ShouldBeTrue();
                mine = await Ok(me, await me.Post($"{Me}/acknowledge", new { version = mine["current"]!["version"]!.GetValue<uint>() }));
                mine["current"]!["acknowledgedAt"].ShouldNotBeNull();
                mine["current"]!["changedSinceAcknowledged"]!.GetValue<bool>().ShouldBeFalse();

                // Той самий зміст — ознайомлення лишається; змінений — скидається («План змінено»).
                plan = await pw.Manager.GetJson($"{Idps}/{id}");
                var actions = Actions(plan);
                var same = new[] { Goal("Вигадана ціль лідерства", goalId, Todo("Вигадане завдання", actions[0]["id"]!.GetValue<Guid>()),
                    new { id = actions[1]["id"]!.GetValue<Guid>(), title = "Вигаданий проєкт" }) };
                plan = await Ok(pw.Manager, await Put(pw.Manager, plan, same));
                plan["changedSinceAcknowledged"]!.GetValue<bool>().ShouldBeFalse();
                var changed = new[] { Goal("Вигадана ціль лідерства", goalId, Todo("Вигадане завдання, уточнене", actions[0]["id"]!.GetValue<Guid>()),
                    new { id = actions[1]["id"]!.GetValue<Guid>(), title = "Вигаданий проєкт" }) };
                plan = await Ok(pw.Manager, await Put(pw.Manager, plan, changed));
                plan["changedSinceAcknowledged"]!.GetValue<bool>().ShouldBeTrue();
                plan["acknowledgedAt"].ShouldBeNull();
                (await me.GetJson(Me))["current"]!["changedSinceAcknowledged"]!.GetValue<bool>().ShouldBeTrue();
                // Вид наявної дії незмінний.
                await ShouldFail(await Put(pw.Manager, plan, [Goal("Вигадана ціль лідерства", goalId, new { id = actions[0]["id"]!.GetValue<Guid>(), kind = "mentoring", title = "x" })]),
                    HttpStatusCode.UnprocessableEntity, "idp_action_invalid");

                // Завдання позначає керівник; повтор — 409; повернути можна.
                var taskId = actions[0]["id"]!.GetValue<Guid>();
                plan = await Ok(pw.Manager, await pw.Manager.Post($"{Idps}/{id}/actions/{taskId}/complete"));
                var task = Actions(plan).Single(a => a["id"]!.GetValue<Guid>() == taskId);
                task["status"]!.GetValue<string>().ShouldBe("done");
                task["doneBy"]!.GetValue<string>().ShouldBe("user");
                plan["progress"]!["done"]!.GetValue<int>().ShouldBe(1);
                plan["progress"]!["total"]!.GetValue<int>().ShouldBe(2);
                await ShouldFail(await pw.Manager.Post($"{Idps}/{id}/actions/{taskId}/complete"), HttpStatusCode.Conflict, "idp_action_not_completable");
                plan = await Ok(pw.Manager, await pw.Manager.Post($"{Idps}/{id}/actions/{taskId}/reopen"));
                Actions(plan).Single(a => a["id"]!.GetValue<Guid>() == taskId)["status"]!.GetValue<string>().ShouldBe("open");
                await ShouldFail(await pw.Manager.Post($"{Idps}/{id}/actions/{taskId}/reopen"), HttpStatusCode.Conflict, "idp_action_not_reopenable");
                plan = await Ok(pw.Manager, await pw.Manager.Post($"{Idps}/{id}/actions/{taskId}/complete"));

                // Перегляд проводить HRBP: стає власником.
                var reviewUrl = $"{Idps}/{id}/reviews";
                await ShouldFail(await pw.Hrbp.Post(reviewUrl, new { comment = "Вигаданий перегляд" }), HttpStatusCode.UnprocessableEntity, "version_required");
                await ShouldFail(await pw.Hrbp.Post(reviewUrl, new { version = V(plan) }), HttpStatusCode.UnprocessableEntity, "comment_required");
                await ShouldFail(await pw.Hrbp.Post(reviewUrl, new { comment = "Вигаданий", nextReviewOn = Today(), version = V(plan) }), HttpStatusCode.UnprocessableEntity,
                    "next_review_invalid");
                await ShouldFail(await pw.Hrbp.Post(reviewUrl, new { comment = "Вигаданий", version = V(plan) - 1 }), HttpStatusCode.Conflict, "concurrency");
                plan = await Ok(pw.Hrbp, await pw.Hrbp.Post(reviewUrl, new { comment = "Вигаданий коментар перегляду", nextReviewOn = Today().AddMonths(2), version = V(plan) }));
                plan["ownerUserId"]!.GetValue<Guid>().ShouldBe(pw.HrbpUser.Id);
                plan["isOwner"]!.GetValue<bool>().ShouldBeTrue();
                plan["nextReviewOn"]!.GetValue<string>().ShouldBe(Today().AddMonths(2).ToString("yyyy-MM-dd"));
                var review = plan["reviews"]![0]!;
                review["comment"]!.GetValue<string>().ShouldBe("Вигаданий коментар перегляду");
                review["doneActions"]!.GetValue<int>().ShouldBe(1);
                review["totalActions"]!.GetValue<int>().ShouldBe(2);
                (await Count($"develop.idp_review where idp_id = '{id}' and comment like 'v1:%'")).ShouldBe(1);
                (await pw.Manager.GetJson($"{Idps}/{id}"))["isOwner"]!.GetValue<bool>().ShouldBeFalse();

                // Закриття — з коментарем; закритий план не змінюється.
                await ShouldFail(await pw.Manager.Post($"{Idps}/{id}/close", new { version = V(plan) }), HttpStatusCode.UnprocessableEntity, "comment_required");
                plan = await Ok(pw.Manager, await pw.Manager.Post($"{Idps}/{id}/close", new { comment = "Вигаданий підсумок", version = V(plan) }));
                plan["status"]!.GetValue<string>().ShouldBe("closed");
                plan["reviews"]!.AsArray().Count(r => r!["closing"]!.GetValue<bool>()).ShouldBe(1);
                (await fx.Sql<Guid>($"select closed_by_user_id from develop.idp where id = '{id}'")).ShouldBe(pw.ManagerUser.Id);
                await ShouldFail(await Put(pw.Manager, plan, changed), HttpStatusCode.Conflict, "idp_status_invalid");
                await ShouldFail(await pw.Manager.Post($"{Idps}/{id}/actions/{taskId}/reopen"), HttpStatusCode.Conflict, "idp_action_not_reopenable");
                await ShouldFail(await me.Post($"{Me}/acknowledge"), HttpStatusCode.NotFound, "idp_not_found");

                mine = await me.GetJson(Me);
                mine["current"].ShouldBeNull();
                var closed = mine["closed"]!.AsArray().Single(x => x!["id"]!.GetValue<Guid>() == id)!;
                closed["reviews"]!.AsArray().Select(r => r!["comment"]?.GetValue<string>()).ShouldContain("Вигаданий підсумок");
                Ids(await pw.Manager.GetJson($"{Idps}?departmentId={pw.W.Dept.Id}")).ShouldNotContain(id);
                Ids(await pw.Manager.GetJson($"{Idps}?departmentId={pw.W.Dept.Id}&status=closed")).ShouldContain(id);

                // ІПР — поза загальним журналом змін; журнал доступу — рядки idp_view.
                (await Count($"audit.change_log where entity_id = '{id}' or entity_id in (select id from develop.idp_goal where idp_id = '{id}') " +
                             $"or entity_id in (select id from develop.idp_action where idp_id = '{id}') or entity_id in (select id from develop.idp_review where idp_id = '{id}')")).ShouldBe(0);
                (await Count($"audit.change_log where module = 'develop' and entity_type in ('Idp', 'IdpGoal', 'IdpAction', 'IdpReview') and occurred_at >= '{Started}'::timestamptz"))
                    .ShouldBe(0);
                (await Count($"audit.access_log where entity_type = 'develop.idp' and entity_id = '{id}' and action = 'idp_view' and user_id = '{pw.ManagerUser.Id}'"))
                    .ShouldBeGreaterThan(3);
            });
        }
        finally { await Cleanup(); }
    }

    [Fact]
    public async Task Course_and_program_actions_use_learning_paths_and_progress_follows_completion()
    {
        await using var pw = await NewPlanWorld();
        try
        {
            var e = await Staff(pw.W);
            var (_, me) = await Account(e);
            var fresh = await NewCourse(pw.W.Admin, "Вигаданий курс ІПР");
            var already = await NewCourse(pw.W.Admin, "Вигаданий курс наявний");
            var inProgram = await NewCourse(pw.W.Admin, "Вигаданий курс програми ІПР");
            var later = await NewCourse(pw.W.Admin, "Вигаданий курс пізніший");
            var manual = (await Assign(pw.W.Admin, already, e.Person.Id))["id"]!.GetValue<Guid>();
            var program = (await Ok(pw.W.Admin, await pw.W.Admin.Post($"{Api}/programs", new
            {
                title = $"Вигадана програма {Guid.NewGuid():N}"[..26], description = "Вигадана", courses = new[] { new { courseId = inProgram, kind = "mandatory", dueDays = (int?)10 } }
            })))["id"]!.GetValue<Guid>();

            var plan = await Create(pw.Manager, e.Person.Id);
            var id = plan["id"]!.GetValue<Guid>();
            plan = await Ok(pw.Manager, await Put(pw.Manager, plan,
                [Goal("Вигадана ціль навчання", null, Course(fresh), Course(already), new { kind = "program", programId = program }, Todo("Вигадане завдання"))]));
            // У чернетці навчання ще не призначено.
            (await Count($"develop.assignment where person_id = '{e.Person.Id}' and course_id = '{fresh}'")).ShouldBe(0);

            plan = await Ok(pw.Manager, await pw.Manager.Post($"{Idps}/{id}/activate", new { version = V(plan) }));
            var assignment = await fx.Sql<Guid>($"select id from develop.assignment where person_id = '{e.Person.Id}' and course_id = '{fresh}'");
            (await fx.Sql<string>($"select source || ':' || source_ref || ':' || kind || ':' || due_on::text from develop.assignment where id = '{assignment}'"))
                .ShouldBe($"idp:{id}:mandatory:{Today().AddMonths(6):yyyy-MM-dd}");
            // Уже призначений курс не дублюється: дія посилається на наявне призначення.
            (await Count($"develop.assignment where person_id = '{e.Person.Id}' and course_id = '{already}'")).ShouldBe(1);
            var enrolment = await fx.Sql<Guid>($"select id from develop.program_enrolment where person_id = '{e.Person.Id}' and program_id = '{program}'");
            (await fx.Sql<string>($"select source || ':' || source_ref from develop.program_enrolment where id = '{enrolment}'")).ShouldBe($"idp:{id}");
            var actions = Actions(plan);
            actions.Single(a => a["courseId"]?.GetValue<Guid>() == fresh)["assignmentId"]!.GetValue<Guid>().ShouldBe(assignment);
            actions.Single(a => a["courseId"]?.GetValue<Guid>() == already)["assignmentId"]!.GetValue<Guid>().ShouldBe(manual);
            actions.Single(a => a["kind"]!.GetValue<string>() == "program")["programEnrolmentId"]!.GetValue<Guid>().ShouldBe(enrolment);
            // Курс позначає лише навчання.
            var freshAction = actions.Single(a => a["courseId"]?.GetValue<Guid>() == fresh)["id"]!.GetValue<Guid>();
            await ShouldFail(await pw.Manager.Post($"{Idps}/{id}/actions/{freshAction}/complete"), HttpStatusCode.Conflict, "idp_action_not_completable");

            // Пройдено курс і програму → development-daily закриває дії (done_by = learning).
            (await pw.W.Admin.Post($"{Api}/assignments/{assignment}/complete", new { completedOn = Today() })).StatusCode.ShouldBe(HttpStatusCode.OK);
            var programAssignment = await fx.Sql<Guid>($"select id from develop.assignment where program_enrolment_id = '{enrolment}'");
            (await pw.W.Admin.Post($"{Api}/assignments/{programAssignment}/complete", new { completedOn = Today() })).StatusCode.ShouldBe(HttpStatusCode.OK);
            await RunDaily();
            await RunDaily();
            plan = await pw.Manager.GetJson($"{Idps}/{id}");
            actions = Actions(plan);
            actions.Single(a => a["id"]!.GetValue<Guid>() == freshAction)["doneBy"]!.GetValue<string>().ShouldBe("learning");
            actions.Single(a => a["kind"]!.GetValue<string>() == "program")["status"]!.GetValue<string>().ShouldBe("done");
            plan["progress"]!["done"]!.GetValue<int>().ShouldBe(2);
            plan["progress"]!["total"]!.GetValue<int>().ShouldBe(4);
            (await me.GetJson(Me))["current"]!["progress"]!["done"]!.GetValue<int>().ShouldBe(2);
            await ShouldFail(await pw.Manager.Post($"{Idps}/{id}/actions/{freshAction}/reopen"), HttpStatusCode.Conflict, "idp_action_not_reopenable");

            // Нова дія курсу в активному плані — призначення одразу; вилучена — призначення плану скасовано, наявне (ручне) — ні.
            var goalId = plan["goals"]![0]!["id"]!.GetValue<Guid>();
            object Keep(JsonNode a) => new { id = a["id"]!.GetValue<Guid>(), title = a["title"]?.GetValue<string>() };
            var withLater = actions.Select(Keep).Append(Course(later)).ToArray();
            plan = await Ok(pw.Manager, await Put(pw.Manager, plan, [Goal("Вигадана ціль навчання", goalId, withLater)]));
            var laterAssignment = await fx.Sql<Guid>($"select id from develop.assignment where person_id = '{e.Person.Id}' and course_id = '{later}'");
            (await fx.Sql<string>($"select source from develop.assignment where id = '{laterAssignment}'")).ShouldBe("idp");
            var kept = Actions(plan).Where(a => a["courseId"]?.GetValue<Guid>() is not { } c || (c != later && c != already)).Select(Keep).ToArray();
            plan = await Ok(pw.Manager, await Put(pw.Manager, plan, [Goal("Вигадана ціль навчання", goalId, kept)]));
            (await fx.Sql<string>($"select status || ':' || cancel_reason from develop.assignment where id = '{laterAssignment}'")).ShouldBe("cancelled:idp_removed");
            (await fx.Sql<string>($"select status from develop.assignment where id = '{manual}'")).ShouldBe("assigned");
            Actions(plan).Count(a => a["status"]!.GetValue<string>() == "dropped").ShouldBe(2);
            plan["progress"]!["total"]!.GetValue<int>().ShouldBe(3);
            // Працівник вилучених дій не бачить.
            ((JsonArray)(await me.GetJson(Me))["current"]!["goals"]![0]!["actions"]!).Count.ShouldBe(3);

            // Закриття навчання не скасовує, скасування — скасовує незавершене навчання плану.
            var plan2Person = await Staff(pw.W);
            var plan2 = await Create(pw.Manager, plan2Person.Person.Id);
            plan2 = await Ok(pw.Manager, await Put(pw.Manager, plan2, [Goal("Вигадана ціль", null, Course(fresh))]));
            plan2 = await Ok(pw.Manager, await pw.Manager.Post($"{Idps}/{plan2["id"]}/activate", new { version = V(plan2) }));
            var a2 = await fx.Sql<Guid>($"select id from develop.assignment where person_id = '{plan2Person.Person.Id}' and course_id = '{fresh}'");
            await ShouldFail(await pw.Manager.Post($"{Idps}/{plan2["id"]}/cancel", new { version = V(plan2) }), HttpStatusCode.UnprocessableEntity, "comment_required");
            plan2 = await Ok(pw.Manager, await pw.Manager.Post($"{Idps}/{plan2["id"]}/cancel", new { comment = "Вигадана причина", version = V(plan2) }));
            plan2["status"]!.GetValue<string>().ShouldBe("cancelled");
            plan2["cancelReason"]!.GetValue<string>().ShouldBe("by_user");
            (await fx.Sql<string>($"select status || ':' || cancel_reason from develop.assignment where id = '{a2}'")).ShouldBe("cancelled:idp_removed");
            plan = await Ok(pw.Manager, await pw.Manager.Post($"{Idps}/{id}/close", new { comment = "Вигаданий підсумок", version = V(plan) }));
            (await fx.Sql<string>($"select status from develop.assignment where id = '{manual}'")).ShouldBe("assigned");
        }
        finally { await Cleanup(); }
    }

    // ---- Видимість ----

    [Fact]
    public async Task Employee_view_hides_nomination_warnings_drafts_and_the_card_shows_nomination_only_to_reserve_viewers()
    {
        await using var pw = await NewPlanWorld();
        try
        {
            var e = await Staff(pw.W);
            var (_, me) = await Account(e);
            var pos2 = await pw.W.Org.Position("Інженер ІПР");
            await pw.W.Org.Unit(pw.W.Dept, pos2, 5m);
            var key = (await Ok(pw.W.Admin, await pw.W.Admin.Post($"{Api}/reserve/key-positions", new { positionId = pos2.Id, departmentId = pw.W.Dept.Id })))["id"]!.GetValue<Guid>();
            _keyPositions.Add(key);
            var nomination = (await Ok(pw.W.Admin, await pw.W.Admin.Post($"{Api}/reserve/nominations",
                new { keyPositionId = key, personId = e.Person.Id, readiness = "one_year", justification = "Вигадане обґрунтування" })))["id"]!.GetValue<Guid>();

            // Номінація чужої особи чи невідома — 404 nomination_not_found.
            var other = await Staff(pw.W);
            await ShouldFail(await pw.Hrbp.Post(Idps, NewPlanBody(other.Person.Id, nominationId: nomination)), HttpStatusCode.NotFound, "nomination_not_found");
            var plan = await Create(pw.Hrbp, e.Person.Id, "Вигаданий план: кадровий резерв", nomination);
            var id = plan["id"]!.GetValue<Guid>();
            plan["nominationId"]!.GetValue<Guid>().ShouldBe(nomination);
            plan["warnings"]!.AsArray().Select(x => x!.GetValue<string>()).ShouldBe(["idp_text_mentions_reserve"]);
            plan = await Ok(pw.Hrbp, await Put(pw.Hrbp, plan, [Goal("Вигадана ціль", null, Todo("Підготувати наступника на ключову посаду"))], "Вигаданий план"));
            plan["warnings"]!.AsArray().Select(x => x!.GetValue<string>()).ShouldBe(["idp_text_mentions_reserve"]);
            plan = await Ok(pw.Hrbp, await pw.Hrbp.Post($"{Idps}/{id}/activate", new { version = V(plan) }));

            // Список наступників резерву показує прогрес ІПР.
            var successor = (await pw.W.Admin.GetJson($"{Api}/reserve/key-positions/{key}"))["successorList"]!.AsArray().Single(s => s!["nominationId"]!.GetValue<Guid>() == nomination)!;
            successor["idp"]!["total"]!.GetValue<int>().ShouldBe(1);
            successor["idp"]!["done"]!.GetValue<int>().ShouldBe(0);

            var text = await (await me.Get(Me)).Content.ReadAsStringAsync();
            text.ShouldNotContain(nomination.ToString());
            text.ShouldNotContain("nominationId");
            text.ShouldNotContain("warnings");
            text.ShouldNotContain("idp_text_mentions_reserve");
            text.ShouldContain("Підготувати наступника");

            // Без тогла резерву номінацію в картці не показано.
            await WithToggle(DevelopmentFeatureKeys.Reserve, false, async () => (await pw.Hrbp.GetJson($"{Idps}/{id}"))["nominationId"].ShouldBeNull());
        }
        finally { await Cleanup(); }
    }

    [Fact]
    public async Task Nobody_manages_an_own_plan_and_without_a_person_link_reads_follow_the_scope_and_create_is_422()
    {
        await using var pw = await NewPlanWorld();
        try
        {
            var managerPerson = await Staff(pw.W);
            var (managerUser, manager) = await Linked("hiring_manager", ScopeKind.Subtree, pw.W.Dept.Id, managerPerson.Person);
            await ShouldFail(await manager.Post(Idps, NewPlanBody(managerPerson.Person.Id)), HttpStatusCode.UnprocessableEntity, "idp_self_forbidden");

            // План керівника веде HRBP; сам керівник його не бачить і не змінює (однаковий 404), навіть як власник.
            var plan = await Active(pw.Hrbp, managerPerson.Person.Id);
            var id = plan["id"]!.GetValue<Guid>();
            await fx.Exec($"update develop.idp set owner_user_id = '{managerUser.Id}', next_review_on = '{Today():yyyy-MM-dd}' where id = '{id}'");
            await ShouldFail(await manager.Get($"{Idps}/{id}"), HttpStatusCode.NotFound, "idp_not_found");
            Ids(await manager.GetJson($"{Idps}?status=all")).ShouldNotContain(id);
            (await InboxKeys(manager)).ShouldNotContain($"development.idp-review:{id}");
            var version = (await pw.Hrbp.GetJson($"{Idps}/{id}"))["version"]!.GetValue<uint>();
            await ShouldFail(await manager.Put($"{Idps}/{id}", new { title = "x", periodFrom = Today(), periodTo = Today(), goals = Array.Empty<object>(), version }),
                HttpStatusCode.NotFound, "idp_not_found");
            await ShouldFail(await manager.Post($"{Idps}/{id}/reviews", new { comment = "x", version }), HttpStatusCode.NotFound, "idp_not_found");
            await ShouldFail(await manager.Post($"{Idps}/{id}/close", new { comment = "x", version }), HttpStatusCode.NotFound, "idp_not_found");
            await ShouldFail(await manager.Post($"{Idps}/{id}/cancel", new { comment = "x", version }), HttpStatusCode.NotFound, "idp_not_found");
            await ShouldFail(await manager.Post($"{Idps}/{id}/actions/{Actions(plan)[0]["id"]}/complete"), HttpStatusCode.NotFound, "idp_not_found");
            (await fx.Sql<string>($"select status from develop.idp where id = '{id}'")).ShouldBe("active");

            // Без зв'язку з особою: список, картка й черга — за областю права (рішення 2026-12-14), створення 422.
            var unlinked = pw.W.Manager;
            var e = await Staff(pw.W);
            await ShouldFail(await unlinked.Post(Idps, NewPlanBody(e.Person.Id)), HttpStatusCode.UnprocessableEntity, "person_link_required");
            Ids(await unlinked.GetJson($"{Idps}?status=all")).ShouldContain(id);
            (await unlinked.Get($"{Idps}/{id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
            // План «без власника» (власник — сам працівник плану) іде всім тримачам області, тепер і без зв'язку.
            (await InboxKeys(unlinked)).ShouldContain($"development.idp-review:{id}");
        }
        finally { await Cleanup(); }
    }

    [Fact]
    public async Task Learning_admin_without_a_person_link_sees_plans_of_the_own_scope_only()
    {
        await using var pw = await NewPlanWorld();
        try
        {
            var inside = await Active(pw.Hrbp, (await Staff(pw.W)).Person.Id);
            var (_, otherHrbp) = await Linked("hrbp", ScopeKind.Subtree, pw.W.Other.Id, (await Staff(pw.W, pw.W.Dept)).Person);
            var outside = await Active(otherHrbp, (await Staff(pw.W, pw.W.Other)).Person.Id);
            var insideId = inside["id"]!.GetValue<Guid>();
            var outsideId = outside["id"]!.GetValue<Guid>();

            // Адміністратор навчання з областю підрозділу, обліковий запис не пов'язано з працівником.
            var adminUser = await fx.CreateUser("learning_admin", ScopeKind.Subtree, pw.W.Dept.Id);
            var admin = fx.ClientFor(adminUser);
            var ids = Ids(await admin.GetJson(Idps));
            ids.ShouldContain(insideId);
            ids.ShouldNotContain(outsideId);
            (await admin.Get($"{Idps}/{insideId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
            await ShouldFail(await admin.Get($"{Idps}/{outsideId}"), HttpStatusCode.NotFound, "idp_not_found");
            await ShouldFail(await admin.Get($"{Idps}?departmentId={pw.W.Other.Id}"), HttpStatusCode.NotFound, "department_not_found");

            // Черга «ІПР на перегляд» на головній: план області — так, чужої області — ні (обидва «належать» адміну, строк сьогодні).
            await fx.Exec($"update develop.idp set owner_user_id = '{adminUser.Id}', next_review_on = '{Today():yyyy-MM-dd}' where id in ('{insideId}', '{outsideId}')");
            var inbox = await InboxKeys(admin);
            inbox.ShouldContain($"development.idp-review:{insideId}");
            inbox.ShouldNotContain($"development.idp-review:{outsideId}");

            // Дії в області без зв'язку доступні: перегляд — 200; чужа область — 404.
            var card = await admin.GetJson($"{Idps}/{insideId}");
            await Ok(admin, await admin.Post($"{Idps}/{insideId}/reviews", new { comment = "Вигаданий перегляд", nextReviewOn = Today().AddDays(30), version = V(card) }));
            var outsideVersion = (await otherHrbp.GetJson($"{Idps}/{outsideId}"))["version"]!.GetValue<uint>();
            await ShouldFail(await admin.Post($"{Idps}/{outsideId}/reviews", new { comment = "x", nextReviewOn = Today().AddDays(30), version = outsideVersion }),
                HttpStatusCode.NotFound, "idp_not_found");

            // Керівник із зв'язком — як і раніше: область без власного плану.
            Ids(await pw.Manager.GetJson(Idps)).ShouldContain(insideId);
        }
        finally { await Cleanup(); }
    }

    [Fact]
    public async Task Unlinked_admin_with_the_verified_work_email_of_a_planned_employee_neither_sees_nor_changes_that_plan()
    {
        await using var pw = await NewPlanWorld();
        try
        {
            var adminUser = await fx.CreateUser("learning_admin", ScopeKind.Subtree, pw.W.Dept.Id);
            var self = await NewEmployee(pw.W, null, adminUser.Email);
            _persons.Add(self.Person.Id);
            var plan = await Active(pw.Hrbp, self.Person.Id);
            var id = plan["id"]!.GetValue<Guid>();
            await fx.Exec($"update develop.idp set owner_user_id = '{adminUser.Id}', next_review_on = '{Today():yyyy-MM-dd}' where id = '{id}'");

            var admin = fx.ClientFor(adminUser, emailVerified: true);
            Ids(await admin.GetJson($"{Idps}?status=all")).ShouldNotContain(id);
            await ShouldFail(await admin.Get($"{Idps}/{id}"), HttpStatusCode.NotFound, "idp_not_found");
            await ShouldFail(await admin.Post($"{Idps}/{id}/reviews", new { comment = "x", nextReviewOn = Today().AddDays(30), version = V(plan) }),
                HttpStatusCode.NotFound, "idp_not_found");
            await ShouldFail(await admin.Post($"{Idps}/{id}/close", new { comment = "x", version = V(plan) }), HttpStatusCode.NotFound, "idp_not_found");
            (await InboxKeys(admin)).ShouldNotContain($"development.idp-review:{id}");
            (await fx.Sql<string>($"select status from develop.idp where id = '{id}'")).ShouldBe("active");

            // Той самий email без підтвердження Keycloak ознакою не є: план видно (ризик Q-311).
            Ids(await fx.ClientFor(adminUser).GetJson($"{Idps}?status=all")).ShouldContain(id);
        }
        finally { await Cleanup(); }
    }

    [Fact]
    public async Task Foreign_scope_answers_an_identical_404_and_validation_codes_hold()
    {
        await using var pw = await NewPlanWorld();
        try
        {
            var e = await Staff(pw.W);
            var plan = await Create(pw.Manager, e.Person.Id);
            var id = plan["id"]!.GetValue<Guid>();
            var (_, foreign) = await Linked("hiring_manager", ScopeKind.Subtree, pw.W.Other.Id, (await Staff(pw.W, pw.W.Other)).Person);
            await ShouldFail(await foreign.Get($"{Idps}/{id}"), HttpStatusCode.NotFound, "idp_not_found");
            await ShouldFail(await foreign.Get($"{Idps}?departmentId={pw.W.Dept.Id}"), HttpStatusCode.NotFound, "department_not_found");
            Ids(await foreign.GetJson($"{Idps}?status=all")).ShouldNotContain(id);
            await ShouldFail(await foreign.Post(Idps, NewPlanBody(e.Person.Id)), HttpStatusCode.NotFound, "person_not_found");
            await ShouldFail(await Put(foreign, plan, []), HttpStatusCode.NotFound, "idp_not_found");
            await ShouldFail(await foreign.Post($"{Idps}/{id}/activate"), HttpStatusCode.NotFound, "idp_not_found");

            await ShouldFail(await pw.Manager.Post(Idps, NewPlanBody(e.Person.Id)), HttpStatusCode.Conflict, "idp_already_open");
            var dup = await pw.Manager.Post(Idps, NewPlanBody(e.Person.Id));
            JsonNode.Parse(await dup.Content.ReadAsStringAsync())!["idpId"]!.GetValue<Guid>().ShouldBe(id);
            var f = await Staff(pw.W);
            await ShouldFail(await pw.Manager.Post(Idps, NewPlanBody(f.Person.Id, " ")), HttpStatusCode.UnprocessableEntity, "idp_title_invalid");
            await ShouldFail(await pw.Manager.Post(Idps, new { personId = f.Person.Id, title = "x", periodFrom = Today(), periodTo = Today().AddDays(-1) }),
                HttpStatusCode.UnprocessableEntity, "idp_period_invalid");
            await ShouldFail(await pw.Manager.Post(Idps, new { personId = f.Person.Id, title = "x", periodFrom = Today(), periodTo = Today().AddMonths(25) }),
                HttpStatusCode.UnprocessableEntity, "idp_period_invalid");
            await ShouldFail(await pw.Manager.Post(Idps, NewPlanBody(Guid.NewGuid())), HttpStatusCode.NotFound, "person_not_found");
            await ShouldFail(await pw.Manager.Get($"{Idps}?status=finished"), HttpStatusCode.UnprocessableEntity, "validation");

            await ShouldFail(await Put(pw.Manager, plan, [Goal("Вигадана", null, new { kind = "task" })]), HttpStatusCode.UnprocessableEntity, "idp_action_invalid");
            await ShouldFail(await Put(pw.Manager, plan, [Goal("Вигадана", null, new { kind = "coaching", title = "x" })]), HttpStatusCode.UnprocessableEntity, "idp_action_invalid");
            await ShouldFail(await Put(pw.Manager, plan, [Goal("Вигадана", null, Course(Guid.NewGuid()))]), HttpStatusCode.UnprocessableEntity, "idp_action_invalid");
            await ShouldFail(await Put(pw.Manager, plan, [Goal(" ", null, Todo("x"))]), HttpStatusCode.UnprocessableEntity, "idp_goal_invalid");
            await ShouldFail(await Put(pw.Manager, plan, [Goal("Вигадана", Guid.NewGuid(), Todo("x"))]), HttpStatusCode.UnprocessableEntity, "idp_goal_invalid");
            await WithSettings(new Dictionary<string, string> { ["development.idp.max-goals"] = "1", ["development.idp.max-actions-per-goal"] = "1" }, async () =>
            {
                await ShouldFail(await Put(pw.Manager, plan, [Goal("Вигадана 1", null, Todo("x")), Goal("Вигадана 2", null, Todo("y"))]), HttpStatusCode.UnprocessableEntity,
                    "idp_too_many_goals");
                await ShouldFail(await Put(pw.Manager, plan, [Goal("Вигадана 1", null, Todo("x"), Todo("y"))]), HttpStatusCode.UnprocessableEntity, "idp_too_many_actions");
            });
            // Чернетку скасовують без коментаря.
            var cancelled = await Ok(pw.Manager, await pw.Manager.Post($"{Idps}/{id}/cancel", new { version = V(plan) }));
            cancelled["status"]!.GetValue<string>().ShouldBe("cancelled");
            (await Create(pw.Manager, e.Person.Id))["status"]!.GetValue<string>().ShouldBe("draft");
        }
        finally { await Cleanup(); }
    }

    // ---- Вхідні, повідомлення, щоденна задача, ретенція ----

    [Fact]
    public async Task Review_inbox_and_notice_go_to_the_owner_and_plan_notifications_reach_the_employee_with_updates_in_app_only()
    {
        await using var pw = await NewPlanWorld();
        try
        {
            await WithSettings(Defaults, async () =>
            {
                var e = await Staff(pw.W);
                var (user, _) = await Account(e);
                var plan = await Active(pw.Manager, e.Person.Id);
                var id = plan["id"]!.GetValue<Guid>();
                await Deliver();
                (await Count($"notify.inbox_item where user_id = '{user.Id}' and dedupe_key = 'development:idp:{id}:activated'")).ShouldBe(1);
                (await Count($"notify.email_outbox where dedupe_key = 'development:idp:{id}:activated'")).ShouldBe(1);

                // Зміна змісту — лише в застосунку, раз на день.
                var goal = plan["goals"]![0]!;
                var actions = Actions(plan);
                for (var i = 0; i < 2; i++)
                {
                    plan = await Ok(pw.Manager, await Put(pw.Manager, plan, [Goal($"Вигадана ціль {i}", goal["id"]!.GetValue<Guid>(),
                        actions.Select(a => (object)new { id = a["id"]!.GetValue<Guid>(), title = a["title"]!.GetValue<string>() }).ToArray())]));
                }
                await Deliver();
                var updated = $"development:idp:{id}:updated:{Today():yyyy-MM-dd}";
                (await Count($"notify.inbox_item where user_id = '{user.Id}' and dedupe_key = '{updated}'")).ShouldBe(1);
                (await Count($"notify.email_outbox where dedupe_key = '{updated}'")).ShouldBe(0);
                (await Count($"platform.outbox_message where type = 'development.idp-updated' and payload::text like '%{id}%'")).ShouldBe(1);

                // Перегляд за 7 днів: вхідні власника; лист і повідомлення — один раз.
                var due = Today().AddDays(3);
                await fx.Exec($"update develop.idp set next_review_on = '{due:yyyy-MM-dd}' where id = '{id}'");
                (await InboxKeys(pw.Manager)).ShouldContain($"development.idp-review:{id}");
                (await InboxKeys(pw.Hrbp)).ShouldNotContain($"development.idp-review:{id}");
                Ids(await pw.Manager.GetJson($"{Idps}?reviewDue=true&departmentId={pw.W.Dept.Id}")).ShouldContain(id);
                await RunDaily();
                await RunDaily();
                await Deliver();
                var reviewKey = $"development:idp:{id}:review:{due:yyyy-MM-dd}";
                (await Count($"notify.inbox_item where user_id = '{pw.ManagerUser.Id}' and dedupe_key = '{reviewKey}'")).ShouldBe(1);
                (await Count($"notify.email_outbox where dedupe_key = '{reviewKey}'")).ShouldBe(1);
                (await Count($"platform.outbox_message where type = 'development.idp-review-due' and payload::text like '%{id}%'")).ShouldBe(1);
                // Події — без назв і текстів.
                (await Count($"platform.outbox_message where type like 'development.idp%' and payload::text like '%{id}%' and payload::text like '%Вигадан%'")).ShouldBe(0);

                // Перегляд провів HRBP: він власник, дія переходить до нього.
                plan = await pw.Hrbp.GetJson($"{Idps}/{id}");
                plan = await Ok(pw.Hrbp, await pw.Hrbp.Post($"{Idps}/{id}/reviews", new { comment = "Вигаданий перегляд", nextReviewOn = Today().AddDays(5), version = V(plan) }));
                (await InboxKeys(pw.Manager)).ShouldNotContain($"development.idp-review:{id}");
                (await InboxKeys(pw.Hrbp)).ShouldContain($"development.idp-review:{id}");
                await WithToggle(DevelopmentFeatureKeys.Idp, false, async () => (await InboxKeys(pw.Hrbp)).ShouldNotContain($"development.idp-review:{id}"));
            });
        }
        finally { await Cleanup(); }
    }

    [Fact]
    public async Task Daily_job_cancels_plans_of_dismissed_people_and_retention_purges_plans_and_their_notifications()
    {
        await using var pw = await NewPlanWorld();
        try
        {
            await WithSettings(new Dictionary<string, string> { ["development.retention-years-after-exit"] = "3" }, async () =>
            {
                var e = await Staff(pw.W);
                var (user, _) = await Account(e);
                var plan = await Active(pw.Manager, e.Person.Id);
                var id = plan["id"]!.GetValue<Guid>();
                await Deliver();
                (await Count($"notify.inbox_item where user_id = '{user.Id}' and dedupe_key like 'development:idp:{id}:%'")).ShouldBe(1);

                await fx.Exec($"update org.employment set end_date = '{Today().AddDays(-1):yyyy-MM-dd}' where id = '{e.Employment.Id}'");
                await RunDaily();
                (await fx.Sql<string>($"select status || ':' || cancel_reason from develop.idp where id = '{id}'")).ShouldBe("cancelled:employment_ended");

                await fx.Exec($"update org.employment set end_date = '{Today().AddYears(-5):yyyy-MM-dd}' where id = '{e.Employment.Id}'");
                await using (var scope = fx.Factory.Services.CreateAsyncScope())
                    await scope.ServiceProvider.GetRequiredService<IDevelopmentJobs>().RunRetention();
                await Deliver();
                (await Count($"develop.idp where person_id = '{e.Person.Id}'")).ShouldBe(0);
                (await Count($"develop.idp_goal where idp_id = '{id}'")).ShouldBe(0);
                (await Count($"develop.idp_review where idp_id = '{id}'")).ShouldBe(0);
                (await Count($"notify.inbox_item where dedupe_key like 'development:idp:{id}:%'")).ShouldBe(0);
                (await Count($"platform.outbox_message where type = 'development.plans-purged' and payload::text like '%{id}%'")).ShouldBe(1);
            });
        }
        finally { await Cleanup(); }
    }

    // ---- Тогли, дозволи, ідемпотентність, журнал доступу ----

    [Fact]
    public async Task Plan_endpoints_answer_404_with_the_toggle_off_and_403_without_the_idp_permission()
    {
        await using var pw = await NewPlanWorld();
        try
        {
            var e = await Staff(pw.W);
            var (_, me) = await Account(e);
            var hrAdmin = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
            (await hrAdmin.Get(Idps)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await hrAdmin.Post(Idps, NewPlanBody(e.Person.Id))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await me.Get(Idps)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await me.Get(Me)).StatusCode.ShouldBe(HttpStatusCode.OK);
            // Працівник без зв'язку з особою: linked = false, ознайомлення — 404.
            var unlinked = fx.ClientFor(await fx.CreateUser("employee", ScopeKind.Own, null));
            (await unlinked.GetJson(Me))["linked"]!.GetValue<bool>().ShouldBeFalse();
            await ShouldFail(await unlinked.Post($"{Me}/acknowledge"), HttpStatusCode.NotFound, "idp_not_found");
            await WithToggle(DevelopmentFeatureKeys.Idp, false, async () =>
            {
                (await pw.Manager.Get(Idps)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
                (await pw.Manager.Post(Idps, NewPlanBody(e.Person.Id))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
                (await me.Get(Me)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
                (await me.Post($"{Me}/acknowledge")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            });
            await WithToggle(DevelopmentFeatureKeys.Module, false, async () => (await pw.Manager.Get(Idps)).StatusCode.ShouldBe(HttpStatusCode.NotFound));
            (await Count($"develop.idp where person_id = '{e.Person.Id}'")).ShouldBe(0);
        }
        finally { await Cleanup(); }
    }

    [Fact]
    public async Task Creation_and_review_replay_with_the_same_key_recheck_visibility_and_without_a_key_the_repeat_is_409()
    {
        await using var pw = await NewPlanWorld();
        try
        {
            var e = await Staff(pw.W);
            await pw.Manager.EnsureAntiforgery();
            async Task<HttpResponseMessage> Send(string url, object body, string? idem)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body, options: ApiClient.Json) };
                if (idem is not null) request.Headers.Add("Idempotency-Key", idem);
                return await pw.Manager.Http.SendAsync(request);
            }
            var createKey = $"c{Guid.NewGuid():N}";
            var body = NewPlanBody(e.Person.Id);
            var first = await Ok(pw.Manager, await Send(Idps, body, createKey));
            var id = first["id"]!.GetValue<Guid>();
            string ViewRows() => $"audit.access_log where entity_type = 'develop.idp' and entity_id = '{id}' and action = 'idp_view' and user_id = '{pw.ManagerUser.Id}'";
            var before = await Count(ViewRows());
            var replay = await Send(Idps, body, createKey);
            replay.Headers.Contains("Idempotency-Replayed").ShouldBeTrue();
            (await pw.Manager.Read<JsonNode>(replay))["id"]!.GetValue<Guid>().ShouldBe(id);
            (await Count(ViewRows())).ShouldBe(before + 1);
            (await Count($"develop.idp where person_id = '{e.Person.Id}'")).ShouldBe(1);
            await ShouldFail(await Send(Idps, body, null), HttpStatusCode.Conflict, "idp_already_open");

            var plan = await Ok(pw.Manager, await Put(pw.Manager, first, [Goal("Вигадана ціль", null, Todo("Вигадане завдання"))]));
            plan = await Ok(pw.Manager, await pw.Manager.Post($"{Idps}/{id}/activate", new { version = V(plan) }));
            var reviewKey = $"r{Guid.NewGuid():N}";
            var reviewBody = new { comment = "Вигаданий перегляд", version = V(plan) };
            await Ok(pw.Manager, await Send($"{Idps}/{id}/reviews", reviewBody, reviewKey));
            (await Send($"{Idps}/{id}/reviews", reviewBody, reviewKey)).Headers.Contains("Idempotency-Replayed").ShouldBeTrue();
            (await Count($"develop.idp_review where idp_id = '{id}'")).ShouldBe(1);

            // План переїхав в інший підрозділ (видимість втрачено): повтор — 404 без збереженої картки.
            await fx.Exec($"update develop.idp set department_id = '{pw.W.Other.Id}' where id = '{id}'");
            var rows = await Count(ViewRows());
            var lost = await Send(Idps, body, createKey);
            var text = await lost.Content.ReadAsStringAsync();
            await ShouldFail(lost, HttpStatusCode.NotFound, "idp_not_found");
            text.ShouldNotContain("Вигадан");
            await ShouldFail(await Send($"{Idps}/{id}/reviews", reviewBody, reviewKey), HttpStatusCode.NotFound, "idp_not_found");
            (await Count(ViewRows())).ShouldBe(rows);
        }
        finally { await Cleanup(); }
    }

    [Fact]
    public async Task Reads_and_changes_answer_503_and_save_nothing_when_the_access_log_fails()
    {
        await using var pw = await NewPlanWorld();
        try
        {
            var e = await Staff(pw.W);
            var f = await Staff(pw.W);
            var plan = await Create(pw.Manager, e.Person.Id);
            plan = await Ok(pw.Manager, await Put(pw.Manager, plan, [Goal("Вигадана ціль", null, Todo("Вигадане завдання"))]));
            var id = plan["id"]!.GetValue<Guid>();
            using var failing = fx.Factory.WithWebHostBuilder(x => x.ConfigureTestServices(services =>
            {
                services.RemoveAll<Hrm.Modules.Audit.Contracts.IAccessLog>();
                services.AddScoped<Hrm.Modules.Audit.Contracts.IAccessLog, FailingAccessLog>();
            }));
            var client = HrmFixture.ClientOn(failing, pw.ManagerUser);

            var read = await client.Get($"{Idps}/{id}");
            var text = await read.Content.ReadAsStringAsync();
            await ShouldFail(read, HttpStatusCode.ServiceUnavailable, "access_log_unavailable");
            text.ShouldNotContain("Вигадан");
            await ShouldFail(await client.Post(Idps, NewPlanBody(f.Person.Id)), HttpStatusCode.ServiceUnavailable, "access_log_unavailable");
            (await Count($"develop.idp where person_id = '{f.Person.Id}'")).ShouldBe(0);
            await ShouldFail(await Put(client, plan, [Goal("Інша ціль", null, Todo("Інше"))]), HttpStatusCode.ServiceUnavailable, "access_log_unavailable");
            await ShouldFail(await client.Post($"{Idps}/{id}/activate", new { version = V(plan) }), HttpStatusCode.ServiceUnavailable, "access_log_unavailable");
            await ShouldFail(await client.Post($"{Idps}/{id}/cancel", new { version = V(plan) }), HttpStatusCode.ServiceUnavailable, "access_log_unavailable");
            (await fx.Sql<string>($"select status from develop.idp where id = '{id}'")).ShouldBe("draft");
            (await Count($"develop.idp_goal where idp_id = '{id}'")).ShouldBe(1);
            (await pw.Manager.GetJson($"{Idps}/{id}"))["version"]!.GetValue<uint>().ShouldBe(V(plan));
        }
        finally { await Cleanup(); }
    }

    // ---- Після рев'ю PR 3 ----

    private static Task<HttpResponseMessage> PutPeriod(ApiClient client, JsonNode plan, DateOnly to, IEnumerable<object> goals) =>
        client.Put($"{Idps}/{plan["id"]}", new
        {
            title = plan["title"]!.GetValue<string>(), periodFrom = plan["periodFrom"]!.GetValue<string>(), periodTo = to, goals, version = plan["version"]!.GetValue<uint>()
        });

    private static List<string> Warnings(JsonNode plan) => plan["warnings"]!.AsArray().Select(x => x!.GetValue<string>()).ToList();

    [Fact]
    public async Task Review_and_closing_comments_are_checked_for_reserve_words_and_plan_notifications_carry_no_title()
    {
        await using var pw = await NewPlanWorld();
        try
        {
            var e = await Staff(pw.W);
            var (user, me) = await Account(e);
            var marker = $"Маркер{Guid.NewGuid():N}"[..18];
            var plan = await Active(pw.Manager, e.Person.Id, $"Вигаданий план {marker}");
            var id = plan["id"]!.GetValue<Guid>();
            Warnings(plan).ShouldBeEmpty();

            // Коментар перегляду бачить працівник: слово резерву — попередження у відповіді перегляду й у картці.
            plan = await Ok(pw.Manager, await pw.Manager.Post($"{Idps}/{id}/reviews", new { comment = "Вигаданий: готуємо до кадрового резерву", version = V(plan) }));
            Warnings(plan).ShouldBe(["idp_text_mentions_reserve"]);
            Warnings(await pw.Manager.GetJson($"{Idps}/{id}")).ShouldBe(["idp_text_mentions_reserve"]);
            (await me.GetJson(Me))["current"]!["reviews"]![0]!["comment"]!.GetValue<string>().ShouldContain("резерву");

            // Зміна змісту — повідомлення idp-updated; лист і повідомлення активації — без назви плану, з кінцем періоду.
            var goal = plan["goals"]![0]!;
            plan = await Ok(pw.Manager, await Put(pw.Manager, plan, [Goal("Вигадана ціль, уточнена", goal["id"]!.GetValue<Guid>(),
                Actions(plan).Select(a => (object)new { id = a["id"]!.GetValue<Guid>(), title = a["title"]!.GetValue<string>() }).ToArray())]));
            await Deliver();
            var keys = $"dedupe_key like 'development:idp:{id}:%'";
            (await Count($"notify.inbox_item where user_id = '{user.Id}' and {keys}")).ShouldBe(2);
            (await Count($"notify.email_outbox where {keys}")).ShouldBe(1);
            (await Count($"notify.inbox_item where {keys} and (title like '%{marker}%' or body like '%{marker}%' or title like '%Вигадан%' or body like '%Вигадан%')")).ShouldBe(0);
            (await Count($"notify.email_outbox where {keys} and (subject like '%{marker}%' or body like '%{marker}%' or body like '%Вигадан%')")).ShouldBe(0);
            var end = Today().AddMonths(6).ToString("dd.MM.yyyy");
            (await Count($"notify.inbox_item where {keys} and body like '%{end}%' and body like '%/me/idp%'")).ShouldBe(2);
            (await Count($"notify.email_outbox where {keys} and body like '%{end}%'")).ShouldBe(1);

            // Підсумок закриття — те саме.
            var closed = await Ok(pw.Manager, await pw.Manager.Post($"{Idps}/{id}/close", new { comment = "Вигаданий підсумок без згадок", version = V(plan) }));
            Warnings(closed).ShouldBe(["idp_text_mentions_reserve"], "попередній коментар перегляду лишається видимим працівнику");
            var other = await Staff(pw.W);
            var plan2 = await Active(pw.Manager, other.Person.Id);
            plan2 = await Ok(pw.Manager, await pw.Manager.Post($"{Idps}/{plan2["id"]}/close", new { comment = "Вигаданий: кандидат у наступники", version = V(plan2) }));
            Warnings(plan2).ShouldBe(["idp_text_mentions_reserve"]);
        }
        finally { await Cleanup(); }
    }

    [Fact]
    public async Task Moving_a_course_and_a_program_to_another_goal_keeps_the_active_learning_and_closes_on_completion()
    {
        await using var pw = await NewPlanWorld();
        try
        {
            var e = await Staff(pw.W);
            var course = await NewCourse(pw.W.Admin, "Вигаданий курс переносу");
            var inProgram = await NewCourse(pw.W.Admin, "Вигаданий курс програми переносу");
            var program = (await Ok(pw.W.Admin, await pw.W.Admin.Post($"{Api}/programs", new
            {
                title = $"Вигадана програма {Guid.NewGuid():N}"[..26], description = "Вигадана", courses = new[] { new { courseId = inProgram, kind = "mandatory", dueDays = (int?)10 } }
            })))["id"]!.GetValue<Guid>();
            var plan = await Create(pw.Manager, e.Person.Id);
            var id = plan["id"]!.GetValue<Guid>();
            plan = await Ok(pw.Manager, await Put(pw.Manager, plan,
                [Goal("Вигадана ціль А", null, Course(course), new { kind = "program", programId = program }), Goal("Вигадана ціль Б", null, Todo("Вигадане завдання"))]));
            plan = await Ok(pw.Manager, await pw.Manager.Post($"{Idps}/{id}/activate", new { version = V(plan) }));
            var assignment = await fx.Sql<Guid>($"select id from develop.assignment where person_id = '{e.Person.Id}' and course_id = '{course}'");
            var enrolment = await fx.Sql<Guid>($"select id from develop.program_enrolment where person_id = '{e.Person.Id}' and program_id = '{program}'");
            var goalA = plan["goals"]![0]!["id"]!.GetValue<Guid>();
            var goalB = plan["goals"]![1]!;
            var todo = goalB["actions"]![0]!["id"]!.GetValue<Guid>();

            // Перенесення в ціль Б: стара дія вилучена, нова — за тим самим активним призначенням і записом (не за скасованим).
            plan = await Ok(pw.Manager, await Put(pw.Manager, plan,
            [
                Goal("Вигадана ціль А", goalA),
                Goal("Вигадана ціль Б", goalB["id"]!.GetValue<Guid>(), new { id = todo, title = "Вигадане завдання" }, Course(course), new { kind = "program", programId = program })
            ]));
            (await fx.Sql<string>($"select status from develop.assignment where id = '{assignment}'")).ShouldBe("assigned");
            (await fx.Sql<string>($"select status from develop.program_enrolment where id = '{enrolment}'")).ShouldBe("active");
            (await Count($"develop.assignment where person_id = '{e.Person.Id}' and course_id = '{inProgram}' and status = 'assigned'")).ShouldBe(1);
            var moved = Actions(plan).Where(a => a["status"]!.GetValue<string>() == "open" && a["kind"]!.GetValue<string>() != "task").ToList();
            moved.Count.ShouldBe(2);
            moved.Single(a => a["kind"]!.GetValue<string>() == "course")["assignmentId"]!.GetValue<Guid>().ShouldBe(assignment);
            moved.Single(a => a["kind"]!.GetValue<string>() == "course")["blocked"]!.GetValue<bool>().ShouldBeFalse();
            moved.Single(a => a["kind"]!.GetValue<string>() == "program")["programEnrolmentId"]!.GetValue<Guid>().ShouldBe(enrolment);
            Actions(plan).Count(a => a["status"]!.GetValue<string>() == "dropped").ShouldBe(2);

            // Запис ІПР у списку записів — без ruleId (source_ref — id плану, а не правила).
            var row = (await pw.W.Admin.GetJson($"{Api}/program-enrolments?programId={program}"))["items"]!.AsArray().Single(x => x!["id"]!.GetValue<Guid>() == enrolment)!;
            row["source"]!.GetValue<string>().ShouldBe("idp");
            row["ruleId"].ShouldBeNull();

            // Пройдено курс → щоденна задача закриває нову дію.
            (await pw.W.Admin.Post($"{Api}/assignments/{assignment}/complete", new { completedOn = Today() })).StatusCode.ShouldBe(HttpStatusCode.OK);
            await RunDaily();
            var done = Actions(await pw.Manager.GetJson($"{Idps}/{id}")).Single(a => a["kind"]!.GetValue<string>() == "course" && a["status"]!.GetValue<string>() != "dropped");
            done["status"]!.GetValue<string>().ShouldBe("done");
            done["doneBy"]!.GetValue<string>().ShouldBe("learning");
        }
        finally { await Cleanup(); }
    }

    [Fact]
    public async Task Action_dates_are_validated_assignments_follow_the_plan_and_cancelled_learning_blocks_the_action()
    {
        await using var pw = await NewPlanWorld();
        try
        {
            var e = await Staff(pw.W);
            var (_, me) = await Account(e);
            var c1 = await NewCourse(pw.W.Admin, "Вигаданий курс строку 1");
            var c2 = await NewCourse(pw.W.Admin, "Вигаданий курс строку 2");
            var c3 = await NewCourse(pw.W.Admin, "Вигаданий курс строку 3");
            var plan = await Create(pw.Manager, e.Person.Id);
            var id = plan["id"]!.GetValue<Guid>();
            await ShouldFail(await Put(pw.Manager, plan, [Goal("Вигадана ціль", null, new { kind = "course", courseId = c1, dueOn = Today().AddMonths(7) })]),
                HttpStatusCode.UnprocessableEntity, "idp_action_invalid");
            await ShouldFail(await Put(pw.Manager, plan, [Goal("Вигадана ціль", null, new { kind = "task", title = "Вигадане", dueOn = Today().AddDays(-1) })]),
                HttpStatusCode.UnprocessableEntity, "idp_action_invalid");
            plan = await Ok(pw.Manager, await Put(pw.Manager, plan, [Goal("Вигадана ціль", null, Course(c1), new { kind = "course", courseId = c2, dueOn = Today().AddDays(10) })]));
            plan = await Ok(pw.Manager, await pw.Manager.Post($"{Idps}/{id}/activate", new { version = V(plan) }));
            string Due(Guid course) => $"select due_on::text from develop.assignment where person_id = '{e.Person.Id}' and course_id = '{course}'";
            (await fx.Sql<string>(Due(c1))).ShouldBe(Today().AddMonths(6).ToString("yyyy-MM-dd"));
            (await fx.Sql<string>(Due(c2))).ShouldBe(Today().AddDays(10).ToString("yyyy-MM-dd"));

            // Новий кінець періоду й строк дії — строки призначень плану; нове призначення — уже з новим кінцем періоду.
            var goal = plan["goals"]![0]!["id"]!.GetValue<Guid>();
            var actions = Actions(plan);
            var a1 = actions.Single(a => a["courseId"]!.GetValue<Guid>() == c1);
            var a2 = actions.Single(a => a["courseId"]!.GetValue<Guid>() == c2);
            var newEnd = Today().AddMonths(4);
            await ShouldFail(await PutPeriod(pw.Manager, plan, newEnd, [Goal("Вигадана ціль", goal, new { id = a1["id"]!.GetValue<Guid>() },
                new { id = a2["id"]!.GetValue<Guid>(), dueOn = Today().AddMonths(5) })]), HttpStatusCode.UnprocessableEntity, "idp_action_invalid");
            plan = await Ok(pw.Manager, await PutPeriod(pw.Manager, plan, newEnd, [Goal("Вигадана ціль", goal, new { id = a1["id"]!.GetValue<Guid>() },
                new { id = a2["id"]!.GetValue<Guid>(), dueOn = Today().AddDays(20) }, Course(c3))]));
            (await fx.Sql<string>(Due(c1))).ShouldBe(newEnd.ToString("yyyy-MM-dd"));
            (await fx.Sql<string>(Due(c2))).ShouldBe(Today().AddDays(20).ToString("yyyy-MM-dd"));
            (await fx.Sql<string>(Due(c3))).ShouldBe(newEnd.ToString("yyyy-MM-dd"));

            // Призначення скасовано поза планом: дія «заблокована» в картці й у /me/idp.
            var assignment1 = a1["assignmentId"]!.GetValue<Guid>();
            (await pw.W.Admin.Post($"{Api}/assignments/{assignment1}/cancel", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);
            await RunDaily();
            var card = Actions(await pw.Manager.GetJson($"{Idps}/{id}"));
            card.Single(a => a["id"]!.GetValue<Guid>() == a1["id"]!.GetValue<Guid>())["blocked"]!.GetValue<bool>().ShouldBeTrue();
            card.Single(a => a["id"]!.GetValue<Guid>() == a2["id"]!.GetValue<Guid>())["blocked"]!.GetValue<bool>().ShouldBeFalse();
            var mine = (await me.GetJson(Me))["current"]!["goals"]![0]!["actions"]!.AsArray();
            mine.Single(a => a!["id"]!.GetValue<Guid>() == a1["id"]!.GetValue<Guid>())!["blocked"]!.GetValue<bool>().ShouldBeTrue();
            mine.Single(a => a!["id"]!.GetValue<Guid>() == a1["id"]!.GetValue<Guid>())!["status"]!.GetValue<string>().ShouldBe("open");
        }
        finally { await Cleanup(); }
    }

    [Fact]
    public async Task Review_due_notice_skips_an_owner_who_lost_access_and_the_review_goes_to_scope_holders()
    {
        await using var pw = await NewPlanWorld();
        try
        {
            await WithSettings(Defaults, async () =>
            {
                var e = await Staff(pw.W);
                var plan = await Active(pw.Manager, e.Person.Id);
                var id = plan["id"]!.GetValue<Guid>();
                var due = Today().AddDays(3);
                await fx.Exec($"update develop.idp set next_review_on = '{due:yyyy-MM-dd}' where id = '{id}'");
                (await InboxKeys(pw.Hrbp)).ShouldNotContain($"development.idp-review:{id}", "власник з доступом — дія лише йому");

                // Власник утратив роль (development.idp.manage): нагадування йому не йде, дію перегляду бачать тримачі області.
                await fx.Exec($"delete from access.role_assignment where user_id = '{pw.ManagerUser.Id}'");
                await RunDaily();
                await Deliver();
                var reviewKey = $"development:idp:{id}:review:{due:yyyy-MM-dd}";
                (await Count($"platform.outbox_message where type = 'development.idp-review-due' and payload::text like '%{id}%'")).ShouldBe(1);
                (await Count($"notify.inbox_item where dedupe_key = '{reviewKey}'")).ShouldBe(0);
                (await Count($"notify.email_outbox where dedupe_key = '{reviewKey}'")).ShouldBe(0);
                (await InboxKeys(pw.Hrbp)).ShouldContain($"development.idp-review:{id}");
            });
        }
        finally { await Cleanup(); }
    }

    [Fact]
    public async Task A_manager_without_the_employee_role_sees_an_own_plan_and_acknowledge_requires_the_version()
    {
        await using var pw = await NewPlanWorld();
        try
        {
            var (_, hr) = await Linked("hrbp", ScopeKind.All, null, (await Staff(pw.W)).Person);
            var managerPerson = await fx.Sql<Guid>($"select employee_id from access.\"user\" where id = '{pw.ManagerUser.Id}'");
            var plan = await Active(hr, managerPerson);
            var id = plan["id"]!.GetValue<Guid>();

            var mine = await pw.Manager.GetJson(Me);
            mine["linked"]!.GetValue<bool>().ShouldBeTrue();
            mine["current"]!["id"]!.GetValue<Guid>().ShouldBe(id);
            var version = mine["current"]!["version"]!.GetValue<uint>();
            await ShouldFail(await pw.Manager.Post($"{Me}/acknowledge", new { }), HttpStatusCode.UnprocessableEntity, "version_required");
            await ShouldFail(await pw.Manager.Post($"{Me}/acknowledge", new { version = version - 1 }), HttpStatusCode.Conflict, "concurrency");
            mine = await Ok(pw.Manager, await pw.Manager.Post($"{Me}/acknowledge", new { version }));
            mine["current"]!["changedSinceAcknowledged"]!.GetValue<bool>().ShouldBeFalse();
            // Власного плану керівник як і раніше не бачить у списку й картці.
            await ShouldFail(await pw.Manager.Get($"{Idps}/{id}"), HttpStatusCode.NotFound, "idp_not_found");
        }
        finally { await Cleanup(); }
    }

    [Fact]
    public async Task Creation_replay_renders_the_current_card_without_a_nomination_the_viewer_no_longer_sees()
    {
        await using var pw = await NewPlanWorld();
        try
        {
            var e = await Staff(pw.W);
            var pos2 = await pw.W.Org.Position("Інженер повтору ІПР");
            await pw.W.Org.Unit(pw.W.Dept, pos2, 5m);
            var key = (await Ok(pw.W.Admin, await pw.W.Admin.Post($"{Api}/reserve/key-positions", new { positionId = pos2.Id, departmentId = pw.W.Dept.Id })))["id"]!.GetValue<Guid>();
            _keyPositions.Add(key);
            var nomination = (await Ok(pw.W.Admin, await pw.W.Admin.Post($"{Api}/reserve/nominations",
                new { keyPositionId = key, personId = e.Person.Id, readiness = "one_year", justification = "Вигадане обґрунтування" })))["id"]!.GetValue<Guid>();
            await pw.Hrbp.EnsureAntiforgery();
            var idem = $"n{Guid.NewGuid():N}";
            var body = NewPlanBody(e.Person.Id, nominationId: nomination);
            async Task<HttpResponseMessage> Send()
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, Idps) { Content = JsonContent.Create(body, options: ApiClient.Json) };
                request.Headers.Add("Idempotency-Key", idem);
                return await pw.Hrbp.Http.SendAsync(request);
            }
            var first = await Ok(pw.Hrbp, await Send());
            first["nominationId"]!.GetValue<Guid>().ShouldBe(nomination);
            await WithToggle(DevelopmentFeatureKeys.Reserve, false, async () =>
            {
                var replay = await Send();
                replay.Headers.Contains("Idempotency-Replayed").ShouldBeTrue();
                var card = await Ok(pw.Hrbp, replay);
                card["id"]!.GetValue<Guid>().ShouldBe(first["id"]!.GetValue<Guid>());
                card["nominationId"].ShouldBeNull();
                (await replay.Content.ReadAsStringAsync()).ShouldNotContain(nomination.ToString());
            });
            (await Count($"develop.idp where person_id = '{e.Person.Id}'")).ShouldBe(1);
        }
        finally { await Cleanup(); }
    }
}
