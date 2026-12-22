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
/// Розвиток персоналу, зріз 2, PR 2: кадровий резерв — ключові посади, номінації, перегляди, наставник, закриття; видимість (себе й свою посаду не бачить
/// ніхто, fail-closed без зв'язку з особою), журнал доступу fail-closed, жодних повідомлень резервісту, вхідна дія перегляду, автозакриття. Перевірки — за
/// власними підрозділами, особами й ключовими посадами тесту; прибирання — за id. Дані вигадані.
/// </summary>
[Collection("hrm")]
public class DevelopmentReserveTests(HrmFixture fixture) : DevelopmentHarness(fixture)
{
    private const string Reserve = Api + "/reserve";
    private const string Justification = "Вигадане обґрунтування: сильні результати сезону";

    private readonly List<Guid> _keyPositions = [];
    private readonly List<Guid> _seenPersons = [];

    /// <summary>Pos2/Unit2 — друга посада підрозділу (можна зробити ключовою); StaffUnit — посада працівників тесту, ніколи не ключова.</summary>
    private sealed record ReserveWorld(World W, Position Pos2, StaffingUnit Unit2, Position StaffPos, StaffingUnit StaffUnit, TestUser HrbpUser, ApiClient Hrbp) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => W.DisposeAsync();
    }

    private async Task<ReserveWorld> NewReserveWorld()
    {
        var w = await NewWorld();
        var pos2 = await w.Org.Position("Інженер Резерв");
        var unit2 = await w.Org.Unit(w.Dept, pos2, 10m);
        var staffPos = await w.Org.Position("Фахівець Резерв");
        var staffUnit = await w.Org.Unit(w.Dept, staffPos, 50m);
        var hrbp = await fx.CreateUser("hrbp", ScopeKind.Subtree, w.Dept.Id);
        return new ReserveWorld(w, pos2, unit2, staffPos, staffUnit, hrbp, fx.ClientFor(hrbp));
    }

    /// <summary>Працівник на посаді працівників тесту (не обіймає жодної ключової посади, якщо не вказано іншої одиниці).</summary>
    private async Task<Employee> Staff(ReserveWorld r, StaffingUnit? unit = null, Department? dept = null)
    {
        var person = await r.W.Org.Person($"Резервний{Guid.NewGuid():N}"[..14], "Тест", $"{Guid.NewGuid():N}"[..10] + "@example.test");
        var u = unit ?? (dept is null ? r.StaffUnit : await r.W.Org.Unit(dept, r.StaffPos, 1m));
        return new Employee(person, await r.W.Org.Employ(person, u, Today().AddDays(-400)));
    }

    /// <summary>Користувач з роллю й зв'язком з особою: employee_id задається до першого запиту (кеш користувача).</summary>
    private async Task<(TestUser User, ApiClient Client)> Linked(string role, ScopeKind scope, Guid? root, Person? person)
    {
        var user = await fx.CreateUser(role, scope, root);
        if (person is not null) await fx.Exec($"update access.\"user\" set employee_id = '{person.Id}' where id = '{user.Id}'");
        return (user, fx.ClientFor(user));
    }

    private async Task<Guid> KeyPosition(ApiClient client, Guid positionId, Guid departmentId)
    {
        var response = await client.Post($"{Reserve}/key-positions", new { positionId, departmentId, note = "Вигадана ключова посада" });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var id = (await client.Read<JsonNode>(response))["id"]!.GetValue<Guid>();
        _keyPositions.Add(id);
        return id;
    }

    private static async Task<JsonNode> Nominate(ApiClient client, Guid keyPositionId, Guid personId, string readiness = "one_year", Guid? mentor = null)
    {
        var response = await client.Post($"{Reserve}/nominations", new { keyPositionId, personId, readiness, justification = Justification, mentorPersonId = mentor });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await client.Read<JsonNode>(response);
    }

    private static async Task ShouldFail(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(status, text);
        (await response.Code()).ShouldBe(code, text);
    }

    /// <summary>Поточна версія номінації (з картки): перегляд і наставник вимагають version.</summary>
    private static async Task<uint> Version(ApiClient client, object id) => (await client.GetJson($"{Reserve}/nominations/{id}"))["version"]!.GetValue<uint>();

    private static List<Guid> Ids(JsonNode page, string field = "id") => page["items"]!.AsArray().Select(i => i![field]!.GetValue<Guid>()).ToList();

    /// <summary>Рядок знімка основного місця для власної особи тесту (детектор інших тестів міг його вже створити): прибирається наприкінці.</summary>
    private async Task SetSeen(Guid personId, Guid employmentId, Guid departmentId, Guid positionId)
    {
        _seenPersons.Add(personId);
        await fx.Exec($"""
            insert into develop.placement_seen (person_id, employment_id, department_id, position_id, is_manager, seen_at)
            values ('{personId}', '{employmentId}', '{departmentId}', '{positionId}', false, now())
            on conflict (person_id) do update set employment_id = excluded.employment_id, department_id = excluded.department_id, position_id = excluded.position_id
            """);
    }

    private async Task Cleanup()
    {
        foreach (var id in _keyPositions)
        {
            await fx.Exec($"delete from develop.nomination where key_position_id = '{id}'");
            await fx.Exec($"delete from develop.key_position where id = '{id}'");
        }
        foreach (var p in _seenPersons) await fx.Exec($"delete from develop.placement_seen where person_id = '{p}'");
    }

    private async Task WithToggle(string key, bool enabled, Func<Task> action)
    {
        var was = await fx.Sql<bool>($"select enabled from settings.feature_toggle where key = '{key}'");
        await fx.Exec($"update settings.feature_toggle set enabled = {enabled} where key = '{key}'");
        try { await action(); }
        finally { await fx.Exec($"update settings.feature_toggle set enabled = {was} where key = '{key}'"); }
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

    private async Task RunDaily()
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IDevelopmentJobs>().RunDaily();
    }

    private sealed class FailingAccessLog : Hrm.Modules.Audit.Contracts.IAccessLog
    {
        private static Hrm.Platform.Domain.AppException Down() =>
            new("access_log_unavailable", "Журнал доступу недоступний, тому дані не показано. Спробуйте пізніше.", 503);

        public Task Record(string entityType, Guid entityId, string action, CancellationToken ct = default) => throw Down();
        public Task RecordMany(string entityType, IReadOnlyCollection<Guid> entityIds, string action, CancellationToken ct = default) => throw Down();
        public Task RecordMany(string entityType, IReadOnlyCollection<Guid> entityIds, string action, string? details, CancellationToken ct = default) => throw Down();
    }

    // ---- Потоки: ключова посада, номінація, перегляд, наставник, закриття ----

    [Fact]
    public async Task Nominate_review_set_mentor_and_close_with_encrypted_texts_and_access_log()
    {
        await using var r = await NewReserveWorld();
        try
        {
            var a = await Staff(r);
            var mentor = await Staff(r);
            var key = await KeyPosition(r.Hrbp, r.W.Pos.Id, r.W.Dept.Id);

            var created = await Nominate(r.Hrbp, key, a.Person.Id, "one_year");
            var id = created["id"]!.GetValue<Guid>();
            created["justification"]!.GetValue<string>().ShouldBe(Justification);
            created["reviews"]!.AsArray().Count.ShouldBe(1);
            created["nextReviewOn"]!.GetValue<string>().ShouldBe(Today().AddMonths(12).ToString("yyyy-MM-dd"));
            created["canManage"]!.GetValue<bool>().ShouldBeTrue();
            (await fx.Sql<string>($"select justification from develop.nomination where id = '{id}'")).ShouldStartWith("v1:");
            (await Count($"develop.nomination_review where nomination_id = '{id}'")).ShouldBe(1);
            // Журнал змін — лише назвою поля: обґрунтування не потрапляє в audit.change_log.
            (await Count($"audit.change_log where entity_id = '{id}' and changes::text like '%сильні результати%'")).ShouldBe(0);

            var reviewed = await r.Hrbp.Post($"{Reserve}/nominations/{id}/reviews",
                new { readiness = "ready_now", comment = "Вигаданий коментар перегляду", nextReviewOn = Today().AddMonths(6), version = created["version"]!.GetValue<uint>() });
            reviewed.StatusCode.ShouldBe(HttpStatusCode.OK, await reviewed.Content.ReadAsStringAsync());
            var after = await r.Hrbp.Read<JsonNode>(reviewed);
            after["readiness"]!.GetValue<string>().ShouldBe("ready_now");
            after["nextReviewOn"]!.GetValue<string>().ShouldBe(Today().AddMonths(6).ToString("yyyy-MM-dd"));
            after["reviews"]!.AsArray().Select(x => x!["comment"]?.GetValue<string>()).ShouldContain("Вигаданий коментар перегляду");
            (await Count($"develop.nomination_review where nomination_id = '{id}' and comment like 'v1:%'")).ShouldBe(1);
            var v1 = after["version"]!.GetValue<uint>();
            await ShouldFail(await r.Hrbp.Post($"{Reserve}/nominations/{id}/reviews", new { readiness = "soon", version = v1 }), HttpStatusCode.UnprocessableEntity, "readiness_invalid");
            await ShouldFail(await r.Hrbp.Post($"{Reserve}/nominations/{id}/reviews", new { readiness = "one_year", nextReviewOn = Today(), version = v1 }),
                HttpStatusCode.UnprocessableEntity, "next_review_invalid");
            // Без версії перегляд і наставник — 422 version_required: зміна не перезапише чужу.
            await ShouldFail(await r.Hrbp.Post($"{Reserve}/nominations/{id}/reviews", new { readiness = "one_year" }), HttpStatusCode.UnprocessableEntity, "version_required");
            await ShouldFail(await r.Hrbp.Put($"{Reserve}/nominations/{id}/mentor", new { mentorPersonId = mentor.Person.Id }), HttpStatusCode.UnprocessableEntity,
                "version_required");
            await ShouldFail(await r.Hrbp.Post($"{Reserve}/nominations/{id}/reviews", new { readiness = "one_year", version = created["version"]!.GetValue<uint>() }),
                HttpStatusCode.Conflict, "concurrency");

            var withMentor = await r.Hrbp.Put($"{Reserve}/nominations/{id}/mentor", new { mentorPersonId = mentor.Person.Id, version = v1 });
            withMentor.StatusCode.ShouldBe(HttpStatusCode.OK, await withMentor.Content.ReadAsStringAsync());
            var mentored = await r.Hrbp.Read<JsonNode>(withMentor);
            mentored["mentor"]!["personId"]!.GetValue<Guid>().ShouldBe(mentor.Person.Id);
            await ShouldFail(await r.Hrbp.Put($"{Reserve}/nominations/{id}/mentor", new { mentorPersonId = mentor.Person.Id, version = v1 }), HttpStatusCode.Conflict, "concurrency");
            await ShouldFail(await r.Hrbp.Put($"{Reserve}/nominations/{id}/mentor", new { mentorPersonId = a.Person.Id, version = mentored["version"]!.GetValue<uint>() }),
                HttpStatusCode.UnprocessableEntity, "reserve_mentor_invalid");

            var closed = await r.Hrbp.Post($"{Reserve}/nominations/{id}/close", new { comment = "Вигадане закриття" });
            closed.StatusCode.ShouldBe(HttpStatusCode.OK, await closed.Content.ReadAsStringAsync());
            var card = await r.Hrbp.Read<JsonNode>(closed);
            card["status"]!.GetValue<string>().ShouldBe("removed");
            card["closedReason"]!.GetValue<string>().ShouldBe("by_hr");
            card["closeComment"]!.GetValue<string>().ShouldBe("Вигадане закриття");
            await ShouldFail(await r.Hrbp.Post($"{Reserve}/nominations/{id}/reviews", new { readiness = "ready_now" }), HttpStatusCode.Conflict, "nomination_closed");
            await ShouldFail(await r.Hrbp.Post($"{Reserve}/nominations/{id}/close"), HttpStatusCode.Conflict, "nomination_closed");

            // Кожна картка — рядок reserve_view до відповіді.
            (await Count($"audit.access_log where entity_type = 'develop.nomination' and entity_id = '{id}' and action = 'reserve_view'")).ShouldBeGreaterThanOrEqualTo(4);
            // Після закриття можна номінувати знову.
            await Nominate(r.Hrbp, key, a.Person.Id, "over_one_year");
        }
        finally { await Cleanup(); }
    }

    [Fact]
    public async Task Key_position_and_nomination_validation_codes()
    {
        await using var r = await NewReserveWorld();
        try
        {
            var a = await Staff(r);
            var foreign = await Staff(r, dept: r.W.Other);
            var noUnit = await r.W.Org.Position("Посада без одиниці Резерв");
            await ShouldFail(await r.Hrbp.Post($"{Reserve}/key-positions", new { positionId = noUnit.Id, departmentId = r.W.Dept.Id }), HttpStatusCode.UnprocessableEntity,
                "key_position_invalid");
            await ShouldFail(await r.Hrbp.Post($"{Reserve}/key-positions", new { positionId = r.W.Pos.Id, departmentId = r.W.Other.Id }), HttpStatusCode.NotFound,
                "department_not_found");
            var key = await KeyPosition(r.Hrbp, r.W.Pos.Id, r.W.Dept.Id);
            var dup = await r.Hrbp.Post($"{Reserve}/key-positions", new { positionId = r.W.Pos.Id, departmentId = r.W.Dept.Id });
            await ShouldFail(dup, HttpStatusCode.Conflict, "key_position_exists");

            async Task<HttpResponseMessage> Post(object body) => await r.Hrbp.Post($"{Reserve}/nominations", body);
            await ShouldFail(await Post(new { keyPositionId = key, personId = a.Person.Id, readiness = "later", justification = "x" }), HttpStatusCode.UnprocessableEntity,
                "readiness_invalid");
            await ShouldFail(await Post(new { keyPositionId = key, personId = a.Person.Id, readiness = "one_year", justification = " " }), HttpStatusCode.UnprocessableEntity,
                "justification_required");
            await ShouldFail(await Post(new { keyPositionId = key, personId = foreign.Person.Id, readiness = "one_year", justification = "x" }), HttpStatusCode.NotFound,
                "person_not_found");
            await ShouldFail(await Post(new { keyPositionId = Guid.NewGuid(), personId = a.Person.Id, readiness = "one_year", justification = "x" }), HttpStatusCode.NotFound,
                "key_position_not_found");

            // Той, хто обіймає посаду (знімок основного місця), — не резервіст.
            var holder = await Staff(r, r.W.Unit);
            await SetSeen(holder.Person.Id, holder.Employment.Id, r.W.Dept.Id, r.W.Pos.Id);
            await ShouldFail(await Post(new { keyPositionId = key, personId = holder.Person.Id, readiness = "one_year", justification = "x" }), HttpStatusCode.UnprocessableEntity,
                "reserve_person_invalid");
            // Звільнений — не резервіст.
            var gone = await Staff(r);
            await fx.Exec($"update org.employment set end_date = '{Today().AddDays(-3):yyyy-MM-dd}' where id = '{gone.Employment.Id}'");
            await ShouldFail(await Post(new { keyPositionId = key, personId = gone.Person.Id, readiness = "one_year", justification = "x" }), HttpStatusCode.UnprocessableEntity,
                "reserve_person_invalid");

            var first = await Nominate(r.Hrbp, key, a.Person.Id);
            var again = await Post(new { keyPositionId = key, personId = a.Person.Id, readiness = "one_year", justification = "x" });
            await ShouldFail(again, HttpStatusCode.Conflict, "nomination_exists");
            JsonNode.Parse(await again.Content.ReadAsStringAsync())!["nominationId"]!.GetValue<Guid>().ShouldBe(first["id"]!.GetValue<Guid>());

            await WithSettings(new Dictionary<string, string> { ["development.reserve.max-successors"] = "2" }, async () =>
            {
                await Nominate(r.Hrbp, key, (await Staff(r)).Person.Id);
                await ShouldFail(await Post(new { keyPositionId = key, personId = (await Staff(r)).Person.Id, readiness = "one_year", justification = "x" }),
                    HttpStatusCode.UnprocessableEntity, "reserve_successors_limit");
            });
        }
        finally { await Cleanup(); }
    }

    // ---- Видимість ----

    [Fact]
    public async Task Manager_sees_team_members_and_successors_of_area_positions_without_justification_and_never_own_position()
    {
        await using var r = await NewReserveWorld();
        try
        {
            var team = await Staff(r);
            var outsider = await Staff(r, dept: r.W.Other);
            // Ключова посада в чужому підрозділі; резервіст — з команди керівника.
            var otherUnitPos = await r.W.Org.Position("Бригадир Резерв");
            await r.W.Org.Unit(r.W.Other, otherUnitPos, 1m);
            var otherKey = await KeyPosition(r.W.Admin, otherUnitPos.Id, r.W.Other.Id);
            var areaKey = await KeyPosition(r.W.Admin, r.Pos2.Id, r.W.Dept.Id);
            var ownKey = await KeyPosition(r.W.Admin, r.W.Pos.Id, r.W.Dept.Id);
            var teamOnOther = (await Nominate(r.W.Admin, otherKey, team.Person.Id, "ready_now"))["id"]!.GetValue<Guid>();
            // Наставник — член команди керівника: запис для HR, керівник його не бачить і не рахує.
            var outsiderOnArea = (await Nominate(r.W.Admin, areaKey, outsider.Person.Id, mentor: team.Person.Id))["id"]!.GetValue<Guid>();
            var teamOnOwn = (await Nominate(r.W.Admin, ownKey, team.Person.Id, "over_one_year"))["id"]!.GetValue<Guid>();

            // Керівник обіймає першу посаду підрозділу (ownKey).
            var managerPerson = await Staff(r, r.W.Unit);
            var (_, manager) = await Linked("hiring_manager", ScopeKind.Subtree, r.W.Dept.Id, managerPerson.Person);

            var list = await manager.GetJson($"{Reserve}/nominations?departmentId={r.W.Dept.Id}");
            Ids(list).ShouldBe([teamOnOther, outsiderOnArea], ignoreOrder: true);
            foreach (var item in list["items"]!.AsArray())
            {
                item!["justification"].ShouldBeNull();
                item["reviews"].ShouldBeNull();
                item["mentor"].ShouldBeNull();
                item["canManage"]!.GetValue<bool>().ShouldBeFalse();
            }
            var card = await manager.GetJson($"{Reserve}/nominations/{teamOnOther}");
            card["justification"].ShouldBeNull();
            card["reviews"].ShouldBeNull();
            card.ToJsonString().ShouldNotContain("сильні результати");
            (await manager.Get($"{Reserve}/nominations/{teamOnOwn}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

            var keys = Ids(await manager.GetJson($"{Reserve}/key-positions?departmentId={r.W.Dept.Id}"));
            keys.ShouldBe([areaKey]);
            (await manager.Get($"{Reserve}/key-positions/{ownKey}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await manager.Get($"{Reserve}/key-positions/{otherKey}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            var detail = await manager.GetJson($"{Reserve}/key-positions/{areaKey}");
            detail["successorList"]!.AsArray().Select(s => s!["nominationId"]!.GetValue<Guid>()).ShouldBe([outsiderOnArea]);
            detail["successorList"]![0]!["mentor"].ShouldBeNull();
            var summary = await manager.GetJson($"{Reserve}/summary?departmentId={r.W.Dept.Id}");
            summary["keyPositions"]!.GetValue<int>().ShouldBe(1);
            summary["covered"]!.GetValue<int>().ShouldBe(1);
            summary["nominees"]!.GetValue<int>().ShouldBe(1);
            summary["mentors"]!.GetValue<int>().ShouldBe(0, "наставник — лише для ролей ведення резерву");
            (await r.W.Admin.GetJson($"{Reserve}/summary?departmentId={r.W.Dept.Id}"))["mentors"]!.GetValue<int>().ShouldBe(1);

            // Керівник іншого підрозділу — нічого з цього; змінювати резерв керівник не може.
            Ids(await r.W.ForeignManager.GetJson($"{Reserve}/nominations")).ShouldNotContain(teamOnOwn);
            (await manager.Post($"{Reserve}/nominations/{outsiderOnArea}/close")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await manager.Post($"{Reserve}/key-positions", new { positionId = r.Pos2.Id, departmentId = r.W.Dept.Id })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            await ShouldFail(await manager.Get($"{Reserve}/summary?departmentId={r.W.Other.Id}"), HttpStatusCode.NotFound, "department_not_found");
        }
        finally { await Cleanup(); }
    }

    [Fact]
    public async Task Hrbp_and_learning_admin_holding_a_key_position_do_not_see_it_anywhere_including_counts_and_inbox()
    {
        await using var r = await NewReserveWorld();
        try
        {
            var holderPerson = await Staff(r, r.W.Unit);
            var a = await Staff(r);
            var b = await Staff(r);
            // Ключову посаду створює адміністратор без зв'язку з особою (ведення без зв'язку дозволено).
            var ownKey = await KeyPosition(r.W.Admin, r.W.Pos.Id, r.W.Dept.Id);
            var areaKey = await KeyPosition(r.W.Admin, r.Pos2.Id, r.W.Dept.Id);
            var onOwn = await Nominate(r.W.Admin, ownKey, a.Person.Id, "ready_now");
            await Nominate(r.W.Admin, areaKey, b.Person.Id, "one_year");
            // Перегляд за 5 днів: вхідна дія перегляду для обох посад.
            foreach (var n in new[] { onOwn })
                (await r.W.Admin.Post($"{Reserve}/nominations/{n["id"]}/reviews", new { readiness = "ready_now", nextReviewOn = Today().AddDays(5), version = n["version"]!.GetValue<uint>() }))
                    .StatusCode.ShouldBe(HttpStatusCode.OK);
            var onArea = Ids(await r.W.Admin.GetJson($"{Reserve}/nominations?departmentId={r.W.Dept.Id}")).Single(id => id != onOwn["id"]!.GetValue<Guid>());
            (await r.W.Admin.Post($"{Reserve}/nominations/{onArea}/reviews", new { readiness = "one_year", nextReviewOn = Today().AddDays(3), version = await Version(r.W.Admin, onArea) }))
                .StatusCode.ShouldBe(HttpStatusCode.OK);

            var (_, hrbp) = await Linked("hrbp", ScopeKind.Subtree, r.W.Dept.Id, holderPerson.Person);
            var (_, admin2) = await Linked("learning_admin", ScopeKind.All, null, holderPerson.Person);
            foreach (var viewer in new[] { hrbp, admin2 })
            {
                Ids(await viewer.GetJson($"{Reserve}/key-positions?departmentId={r.W.Dept.Id}")).ShouldBe([areaKey]);
                (await viewer.Get($"{Reserve}/key-positions/{ownKey}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
                (await viewer.Get($"{Reserve}/nominations/{onOwn["id"]}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
                Ids(await viewer.GetJson($"{Reserve}/nominations?departmentId={r.W.Dept.Id}")).ShouldBe([onArea]);
                var summary = await viewer.GetJson($"{Reserve}/summary?departmentId={r.W.Dept.Id}");
                summary["keyPositions"]!.GetValue<int>().ShouldBe(1);
                summary["readyNow"]!.GetValue<int>().ShouldBe(0, "готовий наступник лише на власній посаді");
                summary["nominees"]!.GetValue<int>().ShouldBe(1);
                var inbox = await InboxKeys(viewer);
                inbox.ShouldContain($"development.reserve-review:{areaKey}");
                inbox.ShouldNotContain($"development.reserve-review:{ownKey}");
                // Свою посаду не веде ніхто: ні номінації, ні перегляду, ні архіву.
                await ShouldFail(await viewer.Post($"{Reserve}/nominations", new { keyPositionId = ownKey, personId = b.Person.Id, readiness = "one_year", justification = "x" }),
                    HttpStatusCode.NotFound, "key_position_not_found");
                await ShouldFail(await viewer.Post($"{Reserve}/nominations/{onOwn["id"]}/reviews", new { readiness = "one_year" }), HttpStatusCode.NotFound, "nomination_not_found");
                await ShouldFail(await viewer.Post($"{Reserve}/key-positions/{ownKey}/archive"), HttpStatusCode.NotFound, "key_position_not_found");
            }
            // Створити ключовою посаду, яку обіймає сам автор, не можна.
            var thirdPos = await r.W.Org.Position("Механік Резерв");
            var thirdUnit = await r.W.Org.Unit(r.W.Dept, thirdPos, 1m);
            var hrbpPerson = await Staff(r, thirdUnit);
            var (_, hrbp3) = await Linked("hrbp", ScopeKind.Subtree, r.W.Dept.Id, hrbpPerson.Person);
            await ShouldFail(await hrbp3.Post($"{Reserve}/key-positions", new { positionId = thirdPos.Id, departmentId = r.W.Dept.Id }), HttpStatusCode.UnprocessableEntity,
                "key_position_invalid");
            // Адміністратор без зв'язку бачить обидві посади й обидві дії.
            var adminInbox = await InboxKeys(r.W.Admin);
            adminInbox.ShouldContain($"development.reserve-review:{ownKey}");
            adminInbox.ShouldContain($"development.reserve-review:{areaKey}");
            await WithToggle(DevelopmentFeatureKeys.Reserve, false, async () =>
                (await InboxKeys(r.W.Admin)).ShouldNotContain(k => k.StartsWith("development.reserve-review", StringComparison.Ordinal)));
        }
        finally { await Cleanup(); }
    }

    [Fact]
    public async Task Without_a_person_link_reserve_read_is_empty_and_404_while_reserve_manage_keeps_access()
    {
        await using var r = await NewReserveWorld();
        try
        {
            var a = await Staff(r);
            var key = await KeyPosition(r.Hrbp, r.Pos2.Id, r.W.Dept.Id);
            var id = (await Nominate(r.Hrbp, key, a.Person.Id, "ready_now"))["id"]!.GetValue<Guid>();
            // Керівник області без зв'язку з особою (Q-33): fail-closed.
            var (_, manager) = await Linked("hiring_manager", ScopeKind.Subtree, r.W.Dept.Id, null);
            (await manager.GetJson($"{Reserve}/nominations"))["items"]!.AsArray().Count.ShouldBe(0);
            (await manager.GetJson($"{Reserve}/key-positions"))["items"]!.AsArray().Count.ShouldBe(0);
            var summary = await manager.GetJson($"{Reserve}/summary");
            summary["keyPositions"]!.GetValue<int>().ShouldBe(0);
            summary["nominees"]!.GetValue<int>().ShouldBe(0);
            (await manager.GetJson($"{Reserve}/summary?departmentId={r.W.Dept.Id}"))["keyPositions"]!.GetValue<int>().ShouldBe(0);
            (await manager.GetJson($"{Reserve}/key-positions?departmentId={r.W.Dept.Id}"))["items"]!.AsArray().Count.ShouldBe(0);
            (await manager.Get($"{Reserve}/nominations/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await manager.Get($"{Reserve}/key-positions/{key}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            // HRBP без зв'язку (r.Hrbp) зберігає доступ.
            Ids(await r.Hrbp.GetJson($"{Reserve}/nominations?departmentId={r.W.Dept.Id}")).ShouldContain(id);
            (await r.Hrbp.GetJson($"{Reserve}/nominations/{id}"))["justification"]!.GetValue<string>().ShouldBe(Justification);
        }
        finally { await Cleanup(); }
    }

    [Fact]
    public async Task The_reservist_never_sees_own_nomination_and_gets_no_notification_event_or_assignment()
    {
        await using var r = await NewReserveWorld();
        try
        {
            var reservistPerson = await Staff(r);
            var mentorPerson = await Staff(r);
            var (reservistUser, reservist) = await Account(reservistPerson);
            var (mentorUser, mentorClient) = await Account(mentorPerson);
            // Резервіст-керівник з reserve.read у власному підрозділі.
            var (_, reservistManager) = await Linked("hiring_manager", ScopeKind.Subtree, r.W.Dept.Id, reservistPerson.Person);
            var key = await KeyPosition(r.Hrbp, r.W.Pos.Id, r.W.Dept.Id);
            var created = await Nominate(r.Hrbp, key, reservistPerson.Person.Id, "ready_now", mentorPerson.Person.Id);
            var id = created["id"]!.GetValue<Guid>();
            (await r.Hrbp.Post($"{Reserve}/nominations/{id}/reviews", new { readiness = "one_year", comment = "Вигаданий", nextReviewOn = Today().AddDays(2), version = await Version(r.Hrbp, id) }))
                .StatusCode.ShouldBe(HttpStatusCode.OK);
            (await r.Hrbp.Put($"{Reserve}/nominations/{id}/mentor", new { mentorPersonId = (Guid?)null, version = await Version(r.Hrbp, id) })).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await r.Hrbp.Put($"{Reserve}/nominations/{id}/mentor", new { mentorPersonId = mentorPerson.Person.Id, version = await Version(r.Hrbp, id) })).StatusCode.ShouldBe(HttpStatusCode.OK);

            // Працівник без дозволів резерву: 403 на всі /reserve.
            foreach (var url in new[] { $"{Reserve}/summary", $"{Reserve}/nominations", $"{Reserve}/nominations/{id}", $"{Reserve}/key-positions" })
            {
                (await reservist.Get(url)).StatusCode.ShouldBe(HttpStatusCode.Forbidden, url);
                (await mentorClient.Get(url)).StatusCode.ShouldBe(HttpStatusCode.Forbidden, url);
            }
            // Резервіст із reserve.read: про себе — порожньо / 404.
            Ids(await reservistManager.GetJson($"{Reserve}/nominations")).ShouldNotContain(id);
            (await reservistManager.Get($"{Reserve}/nominations/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await reservistManager.GetJson($"{Reserve}/summary?departmentId={r.W.Dept.Id}"))["nominees"]!.GetValue<int>().ShouldBe(0);
            // Посада, куди номінований сам глядач, прихована цілком: той самий 404, що й для чужої.
            await ShouldFail(await reservistManager.Get($"{Reserve}/key-positions/{key}"), HttpStatusCode.NotFound, "key_position_not_found");
            Ids(await reservistManager.GetJson($"{Reserve}/key-positions?departmentId={r.W.Dept.Id}")).ShouldNotContain(key);
            (await reservistManager.GetJson($"{Reserve}/summary?departmentId={r.W.Dept.Id}"))["keyPositions"]!.GetValue<int>().ShouldBe(0);
            (await InboxKeys(reservistManager)).ShouldNotContain(k => k.StartsWith("development.reserve", StringComparison.Ordinal));
            // «Моє навчання» резервіста без жодного сліду.
            (await reservist.GetJson($"{Api}/me")).ToJsonString().ShouldNotContain(key.ToString());

            // Жодної події, листа, повідомлення в застосунку чи призначення резервісту й наставнику.
            await fx.Exec("update platform.outbox_message set next_attempt_at = now() where status = 'pending' and next_attempt_at > now()");
            await fx.Drain();
            // Події Org і Access про самих осіб (створення в тесті) можуть нести їхні id: перевіряємо сліди резерву — id номінації й ключової посади.
            foreach (var needle in new[] { id, key })
                (await Count($"platform.outbox_message where created_at >= '{Started}'::timestamptz and payload::text like '%{needle}%'")).ShouldBe(0, needle.ToString());
            (await Count($"notify.inbox_item where user_id in ('{reservistUser.Id}', '{mentorUser.Id}')")).ShouldBe(0);
            (await Count($"notify.email_outbox where created_at >= '{Started}'::timestamptz and to_email in ('{reservistPerson.Person.Email}', '{mentorPerson.Person.Email}', '{reservistUser.Email}', '{mentorUser.Email}')")).ShouldBe(0);
            fx.Email.Sent.ShouldNotContain(m => m.To == reservistPerson.Person.Email || m.To == mentorPerson.Person.Email || m.To == reservistUser.Email || m.To == mentorUser.Email);
            (await Count($"develop.assignment where person_id in ('{reservistPerson.Person.Id}', '{mentorPerson.Person.Id}')")).ShouldBe(0);
            (await Count($"develop.program_enrolment where person_id in ('{reservistPerson.Person.Id}', '{mentorPerson.Person.Id}')")).ShouldBe(0);
        }
        finally { await Cleanup(); }
    }

    // ---- Журнал доступу fail-closed ----

    [Fact]
    public async Task Successor_reads_answer_503_without_data_when_the_access_log_fails_and_write_a_log_row_otherwise()
    {
        await using var r = await NewReserveWorld();
        try
        {
            var a = await Staff(r);
            var key = await KeyPosition(r.Hrbp, r.Pos2.Id, r.W.Dept.Id);
            var id = (await Nominate(r.Hrbp, key, a.Person.Id))["id"]!.GetValue<Guid>();
            using var failing = fx.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
            {
                services.RemoveAll<Hrm.Modules.Audit.Contracts.IAccessLog>();
                services.AddScoped<Hrm.Modules.Audit.Contracts.IAccessLog, FailingAccessLog>();
            }));
            var client = HrmFixture.ClientOn(failing, r.HrbpUser);
            foreach (var url in new[] { $"{Reserve}/key-positions/{key}", $"{Reserve}/nominations/{id}", $"{Reserve}/nominations?departmentId={r.W.Dept.Id}" })
            {
                var response = await client.Get(url);
                var text = await response.Content.ReadAsStringAsync();
                response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable, url + " " + text);
                (await response.Code()).ShouldBe("access_log_unavailable");
                text.ShouldNotContain(a.Person.LastName);
                text.ShouldNotContain("сильні результати");
                (response.Headers.CacheControl?.NoStore).ShouldBe(true);
            }
            // Справжній журнал: рядки reserve_list (картка посади й список) і reserve_view.
            await r.Hrbp.GetJson($"{Reserve}/key-positions/{key}");
            await r.Hrbp.GetJson($"{Reserve}/nominations?departmentId={r.W.Dept.Id}");
            (await Count($"audit.access_log where entity_type = 'develop.nomination' and entity_id = '{id}' and action = 'reserve_list' and user_id = '{r.HrbpUser.Id}'"))
                .ShouldBeGreaterThanOrEqualTo(2);
        }
        finally { await Cleanup(); }
    }

    // ---- Автозакриття ----

    [Fact]
    public async Task Daily_job_closes_nominations_on_dismissal_appointment_and_archive_and_follows_the_department()
    {
        await using var r = await NewReserveWorld();
        try
        {
            var leaver = await Staff(r);
            var appointee = await Staff(r);
            var mover = await Staff(r);
            var stay = await Staff(r);
            var key = await KeyPosition(r.Hrbp, r.W.Pos.Id, r.W.Dept.Id);
            var leaverId = (await Nominate(r.Hrbp, key, leaver.Person.Id))["id"]!.GetValue<Guid>();
            var appointeeId = (await Nominate(r.Hrbp, key, appointee.Person.Id))["id"]!.GetValue<Guid>();
            var moverId = (await Nominate(r.Hrbp, key, mover.Person.Id))["id"]!.GetValue<Guid>();

            await fx.Exec($"update org.employment set end_date = '{Today().AddDays(-1):yyyy-MM-dd}' where id = '{leaver.Employment.Id}'");
            // Резервіста призначено на ключову посаду: знімок основного місця збігся з нею.
            await fx.Exec($"update org.employment set staffing_unit_id = '{r.W.Unit.Id}' where id = '{appointee.Employment.Id}'");
            await SetSeen(appointee.Person.Id, appointee.Employment.Id, r.W.Dept.Id, r.W.Pos.Id);
            // Переведення в інший підрозділ — номінація лишається, знімок підрозділу оновлюється.
            var otherUnit = await r.W.Org.Unit(r.W.Other, r.Pos2, 1m);
            await fx.Exec($"update org.employment set staffing_unit_id = '{otherUnit.Id}' where id = '{mover.Employment.Id}'");

            await RunDaily();
            (await fx.Sql<string>($"select status || ':' || closed_reason from develop.nomination where id = '{leaverId}'")).ShouldBe("removed:employment_ended");
            (await fx.Sql<string>($"select status || ':' || closed_reason from develop.nomination where id = '{appointeeId}'")).ShouldBe("appointed:appointed");
            (await fx.Sql<string>($"select status from develop.nomination where id = '{moverId}'")).ShouldBe("active");
            (await fx.Sql<Guid>($"select department_id from develop.nomination where id = '{moverId}'")).ShouldBe(r.W.Other.Id);

            var stayId = (await Nominate(r.Hrbp, key, stay.Person.Id))["id"]!.GetValue<Guid>();
            // Тогл резерву вимкнено — автозакриття не працює.
            await fx.Exec($"update org.employment set end_date = '{Today().AddDays(-1):yyyy-MM-dd}' where id = '{stay.Employment.Id}'");
            await WithToggle(DevelopmentFeatureKeys.Reserve, false, RunDaily);
            (await fx.Sql<string>($"select status from develop.nomination where id = '{stayId}'")).ShouldBe("active");
            await fx.Exec($"update org.employment set end_date = null where id = '{stay.Employment.Id}'");

            var archived = await r.Hrbp.Post($"{Reserve}/key-positions/{key}/archive");
            archived.StatusCode.ShouldBe(HttpStatusCode.OK, await archived.Content.ReadAsStringAsync());
            (await fx.Sql<string>($"select status || ':' || closed_reason from develop.nomination where id = '{moverId}'")).ShouldBe("removed:key_position_archived");
            (await fx.Sql<string>($"select status || ':' || closed_reason from develop.nomination where id = '{stayId}'")).ShouldBe("removed:key_position_archived");
            Ids(await r.Hrbp.GetJson($"{Reserve}/key-positions?departmentId={r.W.Dept.Id}")).ShouldNotContain(key);
        }
        finally { await Cleanup(); }
    }

    // ---- Тогли, дозволи, ідемпотентність ----

    [Fact]
    public async Task Reserve_endpoints_answer_404_with_the_toggle_off_and_403_without_a_reserve_permission()
    {
        await using var r = await NewReserveWorld();
        try
        {
            var hrAdmin = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
            (await hrAdmin.Get($"{Reserve}/summary")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await hrAdmin.Get($"{Reserve}/nominations")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await r.W.Manager.Post($"{Reserve}/key-positions", new { positionId = r.W.Pos.Id, departmentId = r.W.Dept.Id })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await r.W.Manager.Get($"{Reserve}/summary")).StatusCode.ShouldBe(HttpStatusCode.OK);
            await WithToggle(DevelopmentFeatureKeys.Reserve, false, async () =>
            {
                (await r.Hrbp.Get($"{Reserve}/summary")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
                (await r.Hrbp.Get($"{Reserve}/key-positions")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
                (await r.Hrbp.Post($"{Reserve}/key-positions", new { positionId = r.W.Pos.Id, departmentId = r.W.Dept.Id })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            });
            await WithToggle(DevelopmentFeatureKeys.Module, false, async () => (await r.Hrbp.Get($"{Reserve}/summary")).StatusCode.ShouldBe(HttpStatusCode.NotFound));
        }
        finally { await Cleanup(); }
    }

    [Fact]
    public async Task Nomination_creation_replays_with_the_same_idempotency_key_and_without_a_key_the_repeat_is_409()
    {
        await using var r = await NewReserveWorld();
        try
        {
            var a = await Staff(r);
            var key = await KeyPosition(r.Hrbp, r.Pos2.Id, r.W.Dept.Id);
            await r.Hrbp.EnsureAntiforgery();
            var idem = $"k{Guid.NewGuid():N}";
            async Task<HttpResponseMessage> Post(string? k)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, $"{Reserve}/nominations")
                {
                    Content = JsonContent.Create(new { keyPositionId = key, personId = a.Person.Id, readiness = "one_year", justification = Justification }, options: ApiClient.Json)
                };
                if (k is not null) request.Headers.Add("Idempotency-Key", k);
                return await r.Hrbp.Http.SendAsync(request);
            }
            var first = await r.Hrbp.Read<JsonNode>(await Post(idem));
            var second = await Post(idem);
            second.Headers.Contains("Idempotency-Replayed").ShouldBeTrue();
            (await r.Hrbp.Read<JsonNode>(second))["id"]!.GetValue<Guid>().ShouldBe(first["id"]!.GetValue<Guid>());
            (await Count($"develop.nomination where key_position_id = '{key}' and person_id = '{a.Person.Id}'")).ShouldBe(1);
            await ShouldFail(await Post(null), HttpStatusCode.Conflict, "nomination_exists");
        }
        finally { await Cleanup(); }
    }

    // ---- Зміни після рев'ю PR 2 ----

    [Fact]
    public async Task Reserve_changes_never_reach_the_change_log_and_keep_a_module_trail_of_ids()
    {
        await using var r = await NewReserveWorld();
        try
        {
            var a = await Staff(r);
            var b = await Staff(r);
            var mentor = await Staff(r);
            var key = await KeyPosition(r.Hrbp, r.W.Pos.Id, r.W.Dept.Id);
            var first = await Nominate(r.Hrbp, key, a.Person.Id, mentor: mentor.Person.Id);
            var id = first["id"]!.GetValue<Guid>();
            (await r.Hrbp.Post($"{Reserve}/nominations/{id}/reviews", new { readiness = "ready_now", comment = "Вигаданий", version = first["version"]!.GetValue<uint>() }))
                .StatusCode.ShouldBe(HttpStatusCode.OK);
            (await r.Hrbp.Put($"{Reserve}/nominations/{id}/mentor", new { mentorPersonId = (Guid?)null, version = await Version(r.Hrbp, id) })).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await r.Hrbp.Post($"{Reserve}/nominations/{id}/close", new { comment = "Вигадане" })).StatusCode.ShouldBe(HttpStatusCode.OK);
            var second = (await Nominate(r.Hrbp, key, b.Person.Id))["id"]!.GetValue<Guid>();
            (await r.Hrbp.Post($"{Reserve}/key-positions/{key}/archive")).StatusCode.ShouldBe(HttpStatusCode.OK);

            // Ні рядків про ключову посаду, номінації й перегляди, ні id резервістів чи наставника в audit.change_log.
            var reviews = await fx.Sql<int>($"select count(*)::int from develop.nomination_review where nomination_id in ('{id}', '{second}')");
            reviews.ShouldBe(3);
            (await Count($"audit.change_log where entity_id in ('{key}', '{id}', '{second}') or entity_id in (select id from develop.nomination_review where nomination_id in ('{id}', '{second}'))"))
                .ShouldBe(0);
            (await Count($"audit.change_log where module = 'develop' and entity_type in ('KeyPosition', 'Nomination', 'NominationReview') and occurred_at >= '{Started}'::timestamptz"))
                .ShouldBe(0);
            // Рядки Org і Access про створення самих осіб тесту можуть нести їхні id — шукаємо в усіх інших модулях.
            foreach (var person in new[] { a.Person.Id, b.Person.Id, mentor.Person.Id })
                (await Count($"audit.change_log where occurred_at >= '{Started}'::timestamptz and module not in ('org', 'access') and changes::text like '%{person}%'"))
                    .ShouldBe(0, person.ToString());

            // Власний слід змін модуля — лише id і дати.
            (await fx.Sql<Guid>($"select closed_by_user_id from develop.nomination where id = '{id}'")).ShouldBe(r.HrbpUser.Id);
            (await fx.Sql<Guid>($"select mentor_set_by_user_id from develop.nomination where id = '{id}'")).ShouldBe(r.HrbpUser.Id);
            (await fx.Sql<Guid>($"select closed_by_user_id from develop.nomination where id = '{second}'")).ShouldBe(r.HrbpUser.Id);
            (await fx.Sql<Guid>($"select archived_by_user_id from develop.key_position where id = '{key}'")).ShouldBe(r.HrbpUser.Id);
            (await Count($"develop.key_position where id = '{key}' and archived_at is not null")).ShouldBe(1);
        }
        finally { await Cleanup(); }
    }

    [Fact]
    public async Task Hrbp_who_is_a_reservist_on_a_key_position_gets_an_identical_404_for_reads_and_changes()
    {
        await using var r = await NewReserveWorld();
        try
        {
            var hrbpPerson = await Staff(r);
            var a = await Staff(r);
            var c = await Staff(r);
            var key = await KeyPosition(r.W.Admin, r.W.Pos.Id, r.W.Dept.Id);
            var areaKey = await KeyPosition(r.W.Admin, r.Pos2.Id, r.W.Dept.Id);
            var onA = await Nominate(r.W.Admin, key, a.Person.Id, mentor: c.Person.Id);
            var aId = onA["id"]!.GetValue<Guid>();
            (await r.W.Admin.Post($"{Reserve}/nominations/{aId}/reviews", new { readiness = "ready_now", nextReviewOn = Today().AddDays(3), version = onA["version"]!.GetValue<uint>() }))
                .StatusCode.ShouldBe(HttpStatusCode.OK);
            // HRBP сам наступник на цю посаду.
            await Nominate(r.W.Admin, key, hrbpPerson.Person.Id, "one_year");
            var (_, hrbp) = await Linked("hrbp", ScopeKind.Subtree, r.W.Dept.Id, hrbpPerson.Person);
            var version = await Version(r.W.Admin, aId);

            Ids(await hrbp.GetJson($"{Reserve}/key-positions?departmentId={r.W.Dept.Id}")).ShouldBe([areaKey]);
            await ShouldFail(await hrbp.Get($"{Reserve}/key-positions/{key}"), HttpStatusCode.NotFound, "key_position_not_found");
            await ShouldFail(await hrbp.Get($"{Reserve}/nominations/{aId}"), HttpStatusCode.NotFound, "nomination_not_found");
            Ids(await hrbp.GetJson($"{Reserve}/nominations?departmentId={r.W.Dept.Id}")).ShouldNotContain(aId);
            var summary = await hrbp.GetJson($"{Reserve}/summary?departmentId={r.W.Dept.Id}");
            summary["keyPositions"]!.GetValue<int>().ShouldBe(1);
            summary["nominees"]!.GetValue<int>().ShouldBe(0);
            summary["mentors"]!.GetValue<int>().ShouldBe(0);
            (await InboxKeys(hrbp)).ShouldNotContain($"development.reserve-review:{key}");

            // Зміни — той самий 404, навіть коли ліміт уже вичерпано (повідомлення про ліміт розкрило б кількість наступників).
            await WithSettings(new Dictionary<string, string> { ["development.reserve.max-successors"] = "2" }, async () =>
                await ShouldFail(await hrbp.Post($"{Reserve}/nominations", new { keyPositionId = key, personId = c.Person.Id, readiness = "one_year", justification = "x" }),
                    HttpStatusCode.NotFound, "key_position_not_found"));
            await ShouldFail(await hrbp.Post($"{Reserve}/key-positions/{key}/archive"), HttpStatusCode.NotFound, "key_position_not_found");
            await ShouldFail(await hrbp.Post($"{Reserve}/nominations/{aId}/reviews", new { readiness = "one_year", version }), HttpStatusCode.NotFound, "nomination_not_found");
            await ShouldFail(await hrbp.Put($"{Reserve}/nominations/{aId}/mentor", new { mentorPersonId = (Guid?)null, version }), HttpStatusCode.NotFound, "nomination_not_found");
            await ShouldFail(await hrbp.Post($"{Reserve}/nominations/{aId}/close"), HttpStatusCode.NotFound, "nomination_not_found");
            // Повторне створення тієї самої пари — 409 без id прихованої посади.
            var dup = await hrbp.Post($"{Reserve}/key-positions", new { positionId = r.W.Pos.Id, departmentId = r.W.Dept.Id });
            await ShouldFail(dup, HttpStatusCode.Conflict, "key_position_exists");
            JsonNode.Parse(await dup.Content.ReadAsStringAsync())!["keyPositionId"].ShouldBeNull();
            (await fx.Sql<string>($"select status from develop.key_position where id = '{key}'")).ShouldBe("active");
            (await fx.Sql<string>($"select status from develop.nomination where id = '{aId}'")).ShouldBe("active");
            // Інша посада області — як звичайно.
            (await hrbp.GetJson($"{Reserve}/key-positions/{areaKey}"))["canManage"]!.GetValue<bool>().ShouldBeTrue();
        }
        finally { await Cleanup(); }
    }

    [Fact]
    public async Task Viewer_holding_the_key_position_by_stale_snapshot_part_time_or_future_employment_does_not_see_it()
    {
        await using var r = await NewReserveWorld();
        try
        {
            var a = await Staff(r);
            var key = await KeyPosition(r.W.Admin, r.W.Pos.Id, r.W.Dept.Id);
            var areaKey = await KeyPosition(r.W.Admin, r.Pos2.Id, r.W.Dept.Id);
            var aId = (await Nominate(r.W.Admin, key, a.Person.Id))["id"]!.GetValue<Guid>();

            // 1. Лише застарілий знімок: у Org особа вже на другій посаді, а placement_seen ще на ключовій.
            var stale = await Staff(r);
            await SetSeen(stale.Person.Id, stale.Employment.Id, r.W.Dept.Id, r.W.Pos.Id);
            // 2. Справжнє сумісництво: основне місце — друга посада, сумісництво — ключова; знімка немає.
            var partTime = await Staff(r);
            await fx.Exec($"update org.employment set employment_type = 'main' where id = '{partTime.Employment.Id}'");
            var extra = await r.W.Org.Employ(partTime.Person, r.W.Unit, Today().AddDays(-30), fte: 0.5m);
            await fx.Exec($"update org.employment set employment_type = 'internal_part_time' where id = '{extra.Id}'");
            // 3. Переведення наперед: відносини на ключовій посаді почнуться завтра.
            var future = await Staff(r);
            await r.W.Org.Employ(future.Person, r.W.Unit, Today().AddDays(1));

            foreach (var (label, person) in new[] { ("stale", stale.Person), ("part-time", partTime.Person), ("future", future.Person) })
            {
                var (_, hrbp) = await Linked("hrbp", ScopeKind.Subtree, r.W.Dept.Id, person);
                var (_, manager) = await Linked("hiring_manager", ScopeKind.Subtree, r.W.Dept.Id, person);
                foreach (var viewer in new[] { hrbp, manager })
                {
                    Ids(await viewer.GetJson($"{Reserve}/key-positions?departmentId={r.W.Dept.Id}")).ShouldBe([areaKey], label);
                    (await viewer.Get($"{Reserve}/key-positions/{key}")).StatusCode.ShouldBe(HttpStatusCode.NotFound, label);
                    (await viewer.Get($"{Reserve}/nominations/{aId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound, label);
                    Ids(await viewer.GetJson($"{Reserve}/nominations?departmentId={r.W.Dept.Id}")).ShouldNotContain(aId, label);
                }
            }
            // Сумісник на ключовій посаді — не резервіст (та сама перевірка «обіймає», що й для глядача).
            await ShouldFail(await r.W.Admin.Post($"{Reserve}/nominations", new { keyPositionId = key, personId = partTime.Person.Id, readiness = "one_year", justification = "x" }),
                HttpStatusCode.UnprocessableEntity, "reserve_person_invalid");
        }
        finally { await Cleanup(); }
    }

    [Fact]
    public async Task Daily_job_closes_a_part_time_appointment_and_forgets_a_dismissed_mentor()
    {
        await using var r = await NewReserveWorld();
        try
        {
            var appointee = await Staff(r);
            var reservist = await Staff(r);
            var mentor = await Staff(r);
            var key = await KeyPosition(r.Hrbp, r.W.Pos.Id, r.W.Dept.Id);
            var appointeeId = (await Nominate(r.Hrbp, key, appointee.Person.Id))["id"]!.GetValue<Guid>();
            var reservistId = (await Nominate(r.Hrbp, key, reservist.Person.Id, mentor: mentor.Person.Id))["id"]!.GetValue<Guid>();

            // Сумісництво на ключовій посаді (основне місце й знімок — інші) — призначення.
            await fx.Exec($"update org.employment set employment_type = 'main' where id = '{appointee.Employment.Id}'");
            var extra = await r.W.Org.Employ(appointee.Person, r.W.Unit, Today().AddDays(-1), fte: 0.5m);
            await fx.Exec($"update org.employment set employment_type = 'internal_part_time' where id = '{extra.Id}'");
            // Наставник звільнився.
            await fx.Exec($"update org.employment set end_date = '{Today().AddDays(-1):yyyy-MM-dd}' where id = '{mentor.Employment.Id}'");

            await RunDaily();
            (await fx.Sql<string>($"select status || ':' || closed_reason from develop.nomination where id = '{appointeeId}'")).ShouldBe("appointed:appointed");
            (await fx.Sql<string>($"select status from develop.nomination where id = '{reservistId}'")).ShouldBe("active");
            (await Count($"develop.nomination where id = '{reservistId}' and mentor_person_id is null")).ShouldBe(1);
        }
        finally { await Cleanup(); }
    }

    [Fact]
    public async Task Changes_answer_503_and_save_nothing_when_the_access_log_fails()
    {
        await using var r = await NewReserveWorld();
        try
        {
            var a = await Staff(r);
            var b = await Staff(r);
            var mentor = await Staff(r);
            var key = await KeyPosition(r.Hrbp, r.Pos2.Id, r.W.Dept.Id);
            var created = await Nominate(r.Hrbp, key, a.Person.Id, "one_year");
            var id = created["id"]!.GetValue<Guid>();
            var version = created["version"]!.GetValue<uint>();
            using var failing = fx.Factory.WithWebHostBuilder(x => x.ConfigureTestServices(services =>
            {
                services.RemoveAll<Hrm.Modules.Audit.Contracts.IAccessLog>();
                services.AddScoped<Hrm.Modules.Audit.Contracts.IAccessLog, FailingAccessLog>();
            }));
            var client = HrmFixture.ClientOn(failing, r.HrbpUser);

            await ShouldFail(await client.Post($"{Reserve}/nominations", new { keyPositionId = key, personId = b.Person.Id, readiness = "one_year", justification = Justification }),
                HttpStatusCode.ServiceUnavailable, "access_log_unavailable");
            (await Count($"develop.nomination where key_position_id = '{key}' and person_id = '{b.Person.Id}'")).ShouldBe(0);
            await ShouldFail(await client.Post($"{Reserve}/nominations/{id}/reviews", new { readiness = "ready_now", version }), HttpStatusCode.ServiceUnavailable, "access_log_unavailable");
            await ShouldFail(await client.Put($"{Reserve}/nominations/{id}/mentor", new { mentorPersonId = mentor.Person.Id, version }), HttpStatusCode.ServiceUnavailable,
                "access_log_unavailable");
            await ShouldFail(await client.Post($"{Reserve}/nominations/{id}/close", new { version }), HttpStatusCode.ServiceUnavailable, "access_log_unavailable");
            (await fx.Sql<string>($"select status || ':' || readiness from develop.nomination where id = '{id}'")).ShouldBe("active:one_year");
            (await Count($"develop.nomination where id = '{id}' and mentor_person_id is null")).ShouldBe(1);
            (await Count($"develop.nomination_review where nomination_id = '{id}'")).ShouldBe(1);
            (await Version(r.Hrbp, id)).ShouldBe(version);
        }
        finally { await Cleanup(); }
    }

    [Fact]
    public async Task Idempotent_replay_rechecks_visibility_and_writes_the_access_log()
    {
        await using var r = await NewReserveWorld();
        try
        {
            var hrbpPerson = await Staff(r);
            var a = await Staff(r);
            var key = await KeyPosition(r.W.Admin, r.Pos2.Id, r.W.Dept.Id);
            var (hrbpUser, hrbp) = await Linked("hrbp", ScopeKind.Subtree, r.W.Dept.Id, hrbpPerson.Person);
            await hrbp.EnsureAntiforgery();
            async Task<HttpResponseMessage> Send(string url, object body, string idem)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body, options: ApiClient.Json) };
                request.Headers.Add("Idempotency-Key", idem);
                return await hrbp.Http.SendAsync(request);
            }
            var nominateKey = $"n{Guid.NewGuid():N}";
            var reviewKey = $"r{Guid.NewGuid():N}";
            var nominateBody = new { keyPositionId = key, personId = a.Person.Id, readiness = "one_year", justification = Justification };
            var first = await hrbp.Read<JsonNode>(await Send($"{Reserve}/nominations", nominateBody, nominateKey));
            var id = first["id"]!.GetValue<Guid>();
            var reviewBody = new { readiness = "ready_now", version = first["version"]!.GetValue<uint>() };
            (await Send($"{Reserve}/nominations/{id}/reviews", reviewBody, reviewKey)).StatusCode.ShouldBe(HttpStatusCode.OK);

            // Повтор, поки видно: та сама відповідь і новий рядок reserve_view.
            string ViewRows() => $"audit.access_log where entity_type = 'develop.nomination' and entity_id = '{id}' and action = 'reserve_view' and user_id = '{hrbpUser.Id}'";
            var before = await Count(ViewRows());
            var replay = await Send($"{Reserve}/nominations", nominateBody, nominateKey);
            replay.Headers.Contains("Idempotency-Replayed").ShouldBeTrue();
            (await Count(ViewRows())).ShouldBe(before + 1);
            (await Send($"{Reserve}/nominations/{id}/reviews", reviewBody, reviewKey)).Headers.Contains("Idempotency-Replayed").ShouldBeTrue();
            (await Count(ViewRows())).ShouldBe(before + 2);

            // HRBP став наступником на цю посаду (видимість втрачено): повтор — 404 без збереженої картки й без журналу.
            await Nominate(r.W.Admin, key, hrbpPerson.Person.Id);
            var lost = await Send($"{Reserve}/nominations", nominateBody, nominateKey);
            var text = await lost.Content.ReadAsStringAsync();
            await ShouldFail(lost, HttpStatusCode.NotFound, "key_position_not_found");
            text.ShouldNotContain("сильні результати");
            await ShouldFail(await Send($"{Reserve}/nominations/{id}/reviews", reviewBody, reviewKey), HttpStatusCode.NotFound, "nomination_not_found");
            (await Count(ViewRows())).ShouldBe(before + 2);
        }
        finally { await Cleanup(); }
    }

    private const string People = "/api/v1/manager/people";

    [Fact]
    public async Task Manager_cabinet_shows_only_counts_of_successors_and_hides_own_position()
    {
        await using var r = await NewReserveWorld();
        try
        {
            var key = await KeyPosition(r.Hrbp, r.W.Pos.Id, r.W.Dept.Id);
            var second = await KeyPosition(r.Hrbp, r.Pos2.Id, r.W.Dept.Id);
            var nominee = await Staff(r);
            await Nominate(r.Hrbp, key, nominee.Person.Id, "ready_now");
            var head = await Staff(r);
            var (_, manager) = await Linked("hiring_manager", ScopeKind.Subtree, r.W.Dept.Id, head.Person);

            var raw = await (await manager.Get(People)).Content.ReadAsStringAsync();
            var s = JsonNode.Parse(raw)!["succession"]!;
            s["keyPositions"]!.GetValue<int>().ShouldBe(2);
            s["covered"]!.GetValue<int>().ShouldBe(1);
            var item = s["items"]!.AsArray().Single(i => i!["keyPositionId"]!.GetValue<Guid>() == key)!;
            item["readyNow"]!.GetValue<int>().ShouldBe(1);
            raw.ShouldNotContain(nominee.Person.LastName);
            raw.ShouldNotContain(nominee.Person.Id.ToString());

            // Номінований на другу посаду керівник її не бачить: ні в списку, ні в кількості.
            await Nominate(r.Hrbp, second, head.Person.Id);
            var after = (await manager.GetJson(People))["succession"]!;
            after["keyPositions"]!.GetValue<int>().ShouldBe(1);
            after["items"]!.AsArray().Any(i => i!["keyPositionId"]!.GetValue<Guid>() == second).ShouldBeFalse();

            // Без зв'язку з особою — жодної посади (fail-closed), чужий керівник — своє порожнє.
            var (_, unlinked) = await Linked("hiring_manager", ScopeKind.Subtree, r.W.Dept.Id, null);
            ((await unlinked.GetJson(People))["succession"]?["items"]?.AsArray().Count ?? 0).ShouldBe(0);
            (await r.W.ForeignManager.Get($"{People}?departmentId={r.W.Dept.Id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }
        finally { await Cleanup(); }
    }

    [Fact]
    public async Task Manager_cabinet_people_page_needs_source_rights_and_hides_small_cohort()
    {
        await using var r = await NewReserveWorld();
        var role = await fx.CreateRole("manager.cabinet.read");
        var bare = await fx.ClientFor(await fx.UserWithRole(role, ScopeKind.Subtree, r.W.Dept.Id)).GetJson(People);
        bare["succession"].ShouldBeNull();
        bare["learning"].ShouldBeNull();
        (await fx.ClientFor(await fx.CreateUser("employee", ScopeKind.Own, null)).Get(People)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        for (var i = 0; i < 3; i++) await r.W.Org.Employ(await r.W.Org.Person($"Новий{Guid.NewGuid():N}"[..14], "Тест"), r.StaffUnit, Today().AddDays(-200), i == 0 ? Today().AddDays(-150) : null);
        await WithToggle("manager-cabinet.turnover", true, async () =>
        {
            var early = (await r.W.Manager.GetJson(People))["adaptation"]!["early"]!.AsArray();
            early.Count.ShouldBe(2);
            foreach (var e in early) { e!["state"]!.GetValue<string>().ShouldBe("hidden"); e["left"].ShouldBeNull(); e["hired"].ShouldBeNull(); }
            for (var i = 0; i < 3; i++) await r.W.Org.Employ(await r.W.Org.Person($"Новий{Guid.NewGuid():N}"[..14], "Тест"), r.StaffUnit, Today().AddDays(-300));
            var shown = (await r.W.Manager.GetJson(People))["adaptation"]!["early"]!.AsArray();
            shown[0]!["state"]!.GetValue<string>().ShouldBe("shown");
            shown[0]!["days"]!.GetValue<int>().ShouldBe(90);
            shown[0]!["left"]!.GetValue<int>().ShouldBe(1);
            shown[0]!["hired"]!.GetValue<int>().ShouldBe(6);
        });
        await WithToggle("manager-cabinet.turnover", false, async () => ((await r.W.Manager.GetJson(People))["adaptation"]?["early"]).ShouldBeNull());
        await WithToggle("manager-cabinet.people", false, async () => (await r.W.Manager.Get(People)).StatusCode.ShouldBe(HttpStatusCode.NotFound));
    }

    // ---- Правила reserve і mentor (БВ-4): лише пропозиції координатору ----

    private async Task<Guid> Rule(ApiClient admin, string trigger, Guid course, Guid dept, Guid? position = null)
    {
        var r = await admin.Post($"{Api}/rules", new
        {
            title = "Вигадане правило резерву", trigger, target = "course", courseId = course, kind = "mandatory", dueDays = 20, departmentIds = new[] { dept },
            positionIds = position is { } p ? new[] { p } : []
        });
        r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
        var id = (await admin.Read<JsonNode>(r))["id"]!.GetValue<Guid>();
        (await admin.Post($"{Api}/rules/{id}/activate", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);
        return id;
    }

    private static async Task<List<JsonNode>> Proposals(ApiClient client, params Guid[] rules) =>
        (await client.GetJson($"{Reserve}/proposals"))["items"]!.AsArray().Where(i => rules.Contains(i!["ruleId"]!.GetValue<Guid>())).Select(i => i!).ToList();

    [Fact]
    public async Task Reserve_and_mentor_rules_only_propose_and_the_assignment_never_shows_the_reason()
    {
        await using var r = await NewReserveWorld();
        var rules = new List<Guid>();
        try
        {
            var (_, admin) = await Linked("learning_admin", ScopeKind.All, null, null);
            var courseReserve = await NewCourse(r.W.Admin);
            var courseMentor = await NewCourse(r.W.Admin);
            var key = await KeyPosition(r.Hrbp, r.Pos2.Id, r.W.Dept.Id);
            var before = await Staff(r);
            await Nominate(r.Hrbp, key, before.Person.Id);

            var reserveRule = await Rule(r.W.Admin, "reserve", courseReserve, r.W.Dept.Id, r.StaffPos.Id);
            var mentorRule = await Rule(r.W.Admin, "mentor", courseMentor, r.W.Dept.Id);
            var otherPosition = await Rule(r.W.Admin, "reserve", courseMentor, r.W.Dept.Id, r.Pos2.Id);
            rules.AddRange([reserveRule, mentorRule, otherPosition]);
            // Правило діє лише вперед: внесені раніше пропозиції не дають.
            (await Proposals(admin, [.. rules])).ShouldBeEmpty();

            var nominee = await Staff(r);
            var mentor = await Staff(r);
            var nomination = (await Nominate(r.Hrbp, key, nominee.Person.Id, mentor: mentor.Person.Id))["id"]!.GetValue<Guid>();
            var found = await Proposals(admin, [.. rules]);
            found.Select(p => (p["trigger"]!.GetValue<string>(), p["person"]!["personId"]!.GetValue<Guid>())).ShouldBe(
                [("reserve", nominee.Person.Id), ("mentor", mentor.Person.Id)], ignoreOrder: true);
            (await InboxKeys(admin)).ShouldContain("development.reserve-proposal:pending");
            (await Count($"audit.access_log where entity_id = '{nomination}' and action = 'reserve_list'")).ShouldBeGreaterThan(0);

            // Саме правило нічого не призначило, подій і рядків застосування немає: журнал правила резерву не показує.
            (await Count($"develop.assignment where course_id in ('{courseReserve}', '{courseMentor}')")).ShouldBe(0);
            (await Count($"develop.rule_application where rule_id in ('{reserveRule}', '{mentorRule}')")).ShouldBe(0);

            // HRBP веде резерв, але навчання не призначає; сам наступник із правами адміністратора про себе не бачить.
            (await Proposals(r.Hrbp, [.. rules])).ShouldBeEmpty();
            var (_, self) = await Linked("learning_admin", ScopeKind.All, null, nominee.Person);
            (await Proposals(self, [.. rules])).ShouldBeEmpty();
            await ShouldFail(await self.Post($"{Reserve}/proposals/accept", new { ruleId = reserveRule, nominationId = nomination, personId = nominee.Person.Id }), HttpStatusCode.NotFound, "nomination_not_found");
            var (_, selfMentor) = await Linked("learning_admin", ScopeKind.All, null, mentor.Person);
            (await Proposals(selfMentor, [.. rules])).ShouldHaveSingleItem()["trigger"]!.GetValue<string>().ShouldBe("reserve");

            var accept = new { ruleId = reserveRule, nominationId = nomination, personId = nominee.Person.Id };
            (await admin.Post($"{Reserve}/proposals/accept", accept)).StatusCode.ShouldBe(HttpStatusCode.OK);
            await ShouldFail(await admin.Post($"{Reserve}/proposals/accept", accept), HttpStatusCode.Conflict, "proposal_decided");
            (await Count($"develop.assignment where course_id = '{courseReserve}' and person_id = '{nominee.Person.Id}' and source = 'manual' and coalesce(source_ref, '') = '' and coalesce(note, '') = ''")).ShouldBe(1);
            (await Count($"audit.change_log where entity_type ilike '%proposal%'")).ShouldBe(0);

            var dismiss = new { ruleId = mentorRule, nominationId = nomination, personId = mentor.Person.Id };
            (await admin.Post($"{Reserve}/proposals/dismiss", dismiss)).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await Count($"develop.assignment where course_id = '{courseMentor}'")).ShouldBe(0);
            (await Proposals(admin, [.. rules])).ShouldBeEmpty();

            await WithToggle("development.reserve-proposals", false, async () =>
            {
                (await admin.Get($"{Reserve}/proposals")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
                var off = await r.W.Admin.Post($"{Api}/rules", new { title = "Вигадане", trigger = "reserve", target = "course", courseId = courseReserve, departmentIds = new[] { r.W.Dept.Id } });
                await ShouldFail(off, HttpStatusCode.UnprocessableEntity, "rule_trigger_invalid");
            });
        }
        finally
        {
            await Cleanup();
            foreach (var id in rules) await fx.Exec($"delete from develop.assignment_rule where id = '{id}'");
        }
    }

    [Fact]
    public async Task Proposals_are_not_returned_without_the_access_log()
    {
        await using var r = await NewReserveWorld();
        Guid? rule = null;
        try
        {
            var course = await NewCourse(r.W.Admin);
            rule = await Rule(r.W.Admin, "reserve", course, r.W.Dept.Id);
            var key = await KeyPosition(r.Hrbp, r.Pos2.Id, r.W.Dept.Id);
            var nominee = await Staff(r);
            var nomination = (await Nominate(r.Hrbp, key, nominee.Person.Id))["id"]!.GetValue<Guid>();
            var user = await fx.CreateUser("learning_admin", ScopeKind.All, null);
            await using var broken = fx.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
            {
                services.RemoveAll<Hrm.Modules.Audit.Contracts.IAccessLog>();
                services.AddScoped<Hrm.Modules.Audit.Contracts.IAccessLog, FailingAccessLog>();
            }));
            var client = HrmFixture.ClientOn(broken, user);
            await ShouldFail(await client.Get($"{Reserve}/proposals"), HttpStatusCode.ServiceUnavailable, "access_log_unavailable");
            await ShouldFail(await client.Post($"{Reserve}/proposals/accept", new { ruleId = rule, nominationId = nomination, personId = nominee.Person.Id }), HttpStatusCode.ServiceUnavailable, "access_log_unavailable");
            (await Count($"develop.assignment where course_id = '{course}'")).ShouldBe(0);
        }
        finally
        {
            await Cleanup();
            if (rule is { } id) await fx.Exec($"delete from develop.assignment_rule where id = '{id}'");
        }
    }
}
