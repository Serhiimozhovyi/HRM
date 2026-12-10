using System.Net;
using System.Text.Json.Nodes;
using Hrm.Modules.Development.Contracts;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Hrm.IntegrationTests;

/// <summary>Погоджені запити HR на навчання: передача в Development, обробка, повернення, збої й вимкнені тогли (TDD learning-assignments). Дані вигадані.</summary>
[Collection("hrm")]
public class DevelopmentRequestTests(HrmFixture fixture) : HrRequestHarness(fixture)
{
    private const string Dev = "/api/v1/development";

    private async Task<(JsonNode Request, Guid HrId, ApiClient Admin)> Approved(World w, Employee e)
    {
        var (request, id, admin, _) = await ApprovedWithUser(w, e);
        return (request, id, admin);
    }

    private async Task<(JsonNode Request, Guid HrId, ApiClient Admin, TestUser AdminUser)> ApprovedWithUser(World w, Employee e)
    {
        var approved = await Approved(w, "training", TrainingForm(), e.Employment.Id, w.Manager, w.Hrbp);
        var id = IdOf(approved);
        await fx.Drain();
        var user = await fx.CreateUser("learning_admin", ScopeKind.All, null);
        var admin = fx.ClientFor(user);
        var list = await admin.GetJson($"{Dev}/requests");
        var request = list["items"]!.AsArray().Single(i => i!["hrRequestId"]!.GetValue<Guid>() == id)!;
        return (request, id, admin, user);
    }

    /// <summary>Фабрика, де «Виконано» в HR Admin завжди падає (збій між двома збереженнями); решта порту — справжня.</summary>
    private WebApplicationFactory<Program> WithFailingComplete() =>
        With(services => Decorate<IHrTrainingRequests>(services, (_, inner) => new FailingComplete(inner)));

    private sealed class FailingComplete(IHrTrainingRequests inner) : IHrTrainingRequests
    {
        public Task<HrTrainingRequestInfo?> Get(Guid requestId, CancellationToken ct = default) => inner.Get(requestId, ct);
        public Task Complete(Guid requestId, Guid assignmentId, Guid byUserId, CancellationToken ct = default) => throw new InvalidOperationException("Вигаданий збій HR Admin");
        public Task Release(Guid requestId, Guid byUserId, CancellationToken ct = default) => inner.Release(requestId, byUserId, ct);
    }

    private async Task DevelopmentSync()
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IDevelopmentJobs>().RunSync();
    }

    [Fact]
    public async Task Approved_training_goes_to_development_not_to_hr_and_assigning_a_course_completes_the_hr_request()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var (request, id, admin) = await Approved(w, e);

        (await InboxKeys(w.Hr)).ShouldNotContain($"hr-requests.fulfil:{id}");
        (await fx.Sql<int>($"select count(*)::int from develop.learning_request where hr_request_id = '{id}'")).ShouldBe(1);
        request["status"]!.GetValue<string>().ShouldBe("new");
        (await InboxKeys(admin)).ShouldContain($"development.request:{request["id"]!.GetValue<Guid>()}");

        var assigned = await admin.Post($"{Dev}/requests/{request["id"]!.GetValue<Guid>()}/assign",
            new { newCourse = new { title = "Вигаданий курс із запиту", direction = "hard", format = "online", hours = 8m } });
        assigned.StatusCode.ShouldBe(HttpStatusCode.OK, await assigned.Content.ReadAsStringAsync());

        var card = await Card(w.Manager, id);
        StatusOf(card).ShouldBe("done");
        var done = card["history"]!.AsArray().Last()!;
        done["kind"]!.GetValue<string>().ShouldBe("done");
        (await fx.Sql<int>($"select count(*)::int from develop.assignment where person_id = '{e.Person.Id}'")).ShouldBe(1);
        (await fx.Sql<string>($"select source from develop.course where created_from_request_id = '{id}'")).ShouldBe("hrm");

        // Повтор: той самий запит не створює другого призначення.
        (await admin.Post($"{Dev}/requests/{request["id"]!.GetValue<Guid>()}/assign", new { newCourse = new { title = "Ще раз", direction = "hard", format = "online" } })).IsSuccessStatusCode.ShouldBeFalse();
        (await fx.Sql<int>($"select count(*)::int from develop.assignment where person_id = '{e.Person.Id}'")).ShouldBe(1);
    }

    [Fact]
    public async Task Returning_a_request_gives_it_back_to_hr_for_manual_fulfilment()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var (request, id, admin) = await Approved(w, e);

        (await admin.Post($"{Dev}/requests/{request["id"]!.GetValue<Guid>()}/return")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await InboxKeys(w.Hr)).ShouldContain($"hr-requests.fulfil:{id}");
        (await w.Manager.Post($"{Api}/{id}/done", new { })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await w.Hr.Post($"{Api}/{id}/done", new { note = "Виконано кадровиком" })).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Foreign_scope_does_not_see_the_request_and_a_user_without_the_permission_gets_forbidden()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var (request, _, _) = await Approved(w, e);
        var rid = request["id"]!.GetValue<Guid>();

        var foreign = fx.ClientFor(await fx.CreateUser("learning_admin", ScopeKind.Subtree, w.Other.Id));
        (await foreign.Get($"{Dev}/requests/{rid}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await foreign.GetJson($"{Dev}/requests"))["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()).ShouldNotContain(rid);
        (await w.Manager.Get($"{Dev}/requests")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_failed_completion_in_hr_admin_is_retried_by_the_sync_job()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var (request, id, _, adminUser) = await ApprovedWithUser(w, e);
        var rid = request["id"]!.GetValue<Guid>();

        // Справжній збій: у цій фабриці IHrTrainingRequests.Complete кидає. Призначення зберігається, запит HR лишається погодженим.
        await using var failing = WithFailingComplete();
        var assigned = await ClientOn(failing, adminUser).Post($"{Dev}/requests/{rid}/assign", new { newCourse = new { title = "Курс для повтору", direction = "soft", format = "online" } });
        assigned.StatusCode.ShouldBe(HttpStatusCode.OK, await assigned.Content.ReadAsStringAsync());
        (await fx.Sql<int>($"select count(*)::int from develop.learning_request where id = '{rid}' and status = 'assigned' and hr_done_at is null")).ShouldBe(1);
        StatusOf(await Card(w.Manager, id)).ShouldBe("approved");

        await DevelopmentSync();
        (await fx.Sql<int>($"select count(*)::int from develop.learning_request where id = '{rid}' and hr_done_at is not null")).ShouldBe(1);
        StatusOf(await Card(w.Manager, id)).ShouldBe("done");
    }

    [Fact]
    public async Task Turning_the_toggle_off_after_handover_returns_only_unhandled_requests_and_development_never_closes_hr_work()
    {
        await using var w = await NewWorld();
        var fresh = await NewEmployee(w);
        var handled = await NewEmployee(w);
        var (r1, id1, admin, _) = await ApprovedWithUser(w, fresh);
        var (r2, id2, _, adminUser) = await ApprovedWithUser(w, handled);

        // r2: курс призначено, але «Виконано» в HR Admin не дійшло (збій) — запит за Development, кадровику не повертається.
        await using (var failing = WithFailingComplete())
            (await ClientOn(failing, adminUser).Post($"{Dev}/requests/{r2["id"]!.GetValue<Guid>()}/assign",
                new { newCourse = new { title = "Вигаданий курс r2", direction = "soft", format = "online" } })).StatusCode.ShouldBe(HttpStatusCode.OK);

        await WithToggleOff(DevelopmentFeatureKeys.HrRequests, async () =>
        {
            await Sync();
            var keys = await InboxKeys(w.Hr);
            keys.ShouldContain($"hr-requests.fulfil:{id1}");
            keys.ShouldNotContain($"hr-requests.fulfil:{id2}");
            (await fx.Sql<int>($"select count(*)::int from hradmin.hr_request_event where request_id = '{id1}' and kind = 'handover_returned'")).ShouldBe(1);

            // Запит, повернутий кадровику, Development не закриває (Complete — без змін).
            await using var scope = fx.Factory.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IHrTrainingRequests>().Complete(id1, Guid.NewGuid(), Guid.Empty);
            StatusOf(await Card(w.Manager, id1)).ShouldBe("approved");
        });

        // Тогл знову ввімкнено: development-sync знімає r1 (returned) і довершує r2.
        await DevelopmentSync();
        (await fx.Sql<string>($"select status from develop.learning_request where id = '{r1["id"]!.GetValue<Guid>()}'")).ShouldBe("returned");
        (await admin.Post($"{Dev}/requests/{r1["id"]!.GetValue<Guid>()}/assign", new { newCourse = new { title = "Запізно", direction = "soft", format = "online" } }))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await InboxKeys(admin)).ShouldNotContain($"development.request:{r1["id"]!.GetValue<Guid>()}");
        StatusOf(await Card(w.Manager, id1)).ShouldBe("approved");
        (await InboxKeys(w.Hr)).ShouldContain($"hr-requests.fulfil:{id1}");
        StatusOf(await Card(w.Manager, id2)).ShouldBe("done");
    }

    [Fact]
    public async Task A_handover_that_never_reaches_development_goes_back_to_hr_after_the_retries()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var approved = await Approved(w, "training", TrainingForm(), e.Employment.Id, w.Manager, w.Hrbp);
        var id = IdOf(approved);
        await fx.Drain();
        (await InboxKeys(w.Hr)).ShouldNotContain($"hr-requests.fulfil:{id}");

        // Усі повтори вичерпано, запису в Development так і немає (подія губилася або обробник пропускав запит).
        await fx.Exec($"delete from develop.learning_request where hr_request_id = '{id}'");
        await fx.Exec($"update hradmin.hr_request set handover_attempts = 10, handover_at = now() - interval '2 hours' where id = '{id}'");
        await Sync();

        (await InboxKeys(w.Hr)).ShouldContain($"hr-requests.fulfil:{id}");
        (await fx.Sql<int>($"select count(*)::int from hradmin.hr_request_event where request_id = '{id}' and kind = 'handover_failed'")).ShouldBe(1);
        (await fx.Sql<int>($"select count(*)::int from hradmin.hr_request where id = '{id}' and handover is null")).ShouldBe(1);
    }

    [Fact]
    public async Task A_request_handed_to_development_is_not_marked_overdue_for_hr()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var approved = await Approved(w, "training", TrainingForm(), e.Employment.Id, w.Manager, w.Hrbp);
        var id = IdOf(approved);
        await fx.Drain();
        await fx.Exec($"update hradmin.hr_request set due_on = '{Today().AddDays(-3):yyyy-MM-dd}' where id = '{id}'");

        await Daily(KyivAt(Today(), 9, 0));
        (await fx.Sql<int>($"select count(*)::int from hradmin.hr_request_event where request_id = '{id}' and kind = 'overdue'")).ShouldBe(0);
    }

    [Fact]
    public async Task With_the_hr_requests_toggle_off_training_keeps_the_old_manual_fulfilment()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        await WithToggleOff(DevelopmentFeatureKeys.HrRequests, async () =>
        {
            var approved = await Approved(w, "training", TrainingForm(), e.Employment.Id, w.Manager, w.Hrbp);
            var id = IdOf(approved);
            await fx.Drain();
            (await InboxKeys(w.Hr)).ShouldContain($"hr-requests.fulfil:{id}");
            (await fx.Sql<int>($"select count(*)::int from develop.learning_request where hr_request_id = '{id}'")).ShouldBe(0);
        });
    }

    [Fact]
    public async Task A_lost_handover_event_is_resent_by_the_hr_sync_job()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var approved = await Approved(w, "training", TrainingForm(), e.Employment.Id, w.Manager, w.Hrbp);
        var id = IdOf(approved);
        await fx.Drain();
        // Подію «втрачено»: запис у Development прибрано, а запит HR далі чекає на передачу.
        await fx.Exec($"delete from develop.learning_request where hr_request_id = '{id}'");
        await fx.Exec($"update hradmin.hr_request set handover_at = now() - interval '2 hours' where id = '{id}'");
        await Sync();
        await fx.Drain();
        (await fx.Sql<int>($"select count(*)::int from develop.learning_request where hr_request_id = '{id}'")).ShouldBe(1);
    }
}
