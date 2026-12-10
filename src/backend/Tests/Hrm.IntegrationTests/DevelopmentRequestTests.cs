using System.Net;
using System.Text.Json.Nodes;
using Hrm.Modules.Development.Contracts;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>Погоджені запити HR на навчання: передача в Development, обробка, повернення, збої й вимкнені тогли (TDD learning-assignments). Дані вигадані.</summary>
[Collection("hrm")]
public class DevelopmentRequestTests(HrmFixture fixture) : HrRequestHarness(fixture)
{
    private const string Dev = "/api/v1/development";

    private async Task<(JsonNode Request, Guid HrId, ApiClient Admin)> Approved(World w, Employee e)
    {
        var approved = await Approved(w, "training", TrainingForm(), e.Employment.Id, w.Manager, w.Hrbp);
        var id = IdOf(approved);
        await fx.Drain();
        var admin = fx.ClientFor(await fx.CreateUser("learning_admin", ScopeKind.All, null));
        var list = await admin.GetJson($"{Dev}/requests");
        var request = list["items"]!.AsArray().Single(i => i!["hrRequestId"]!.GetValue<Guid>() == id)!;
        return (request, id, admin);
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
        var (request, id, admin) = await Approved(w, e);
        var rid = request["id"]!.GetValue<Guid>();

        // «Збій» HR Admin: запит повертається в стан, у якому Complete не проходить, а Development про це не знає; sync повторить завершення.
        await fx.Exec($"update develop.learning_request set hr_attempts = 0 where id = '{rid}'");
        var assigned = await admin.Post($"{Dev}/requests/{rid}/assign", new { newCourse = new { title = "Курс для повтору", direction = "soft", format = "online" } });
        assigned.StatusCode.ShouldBe(HttpStatusCode.OK, await assigned.Content.ReadAsStringAsync());
        await fx.Exec($"update develop.learning_request set hr_done_at = null, hr_next_attempt_at = null where id = '{rid}'");

        await using var scope = fx.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IDevelopmentJobs>().RunSync();
        (await fx.Sql<int>($"select count(*)::int from develop.learning_request where id = '{rid}' and hr_done_at is not null")).ShouldBe(1);
        StatusOf(await Card(w.Manager, id)).ShouldBe("done");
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
