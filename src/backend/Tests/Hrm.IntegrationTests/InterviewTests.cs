using System.Net;
using System.Text.Json.Nodes;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.IntegrationTests;

/// <summary>Співбесіди (БВ-14): слоти, конфлікти, перенесення, сповіщення, закриття заявки, область видимості. Усі дані вигадані.</summary>
[Collection("hrm")]
public class InterviewTests(HrmFixture fx)
{
    private const string Api = "/api/v1/recruiting";

    private static object Body(JsonNode slot, IEnumerable<Guid> people, bool ignore = false, string format = "online", string? place = "https://meet.example.test/x") => new
    {
        kind = "manager", format, place, note = "Внутрішня примітка", startsAt = slot["startsAt"]!.GetValue<DateTimeOffset>(),
        endsAt = slot["endsAt"]!.GetValue<DateTimeOffset>(), participantIds = people, notifyCandidate = true, ignoreConflicts = ignore
    };

    private static async Task<(Guid Application, string Email)> Candidate(Slice1Scenario s, Guid vacancy, string name)
    {
        var email = Slice1Scenario.UniqueEmail();
        var candidate = await s.NewCandidate(s.RecruiterEast, name, email);
        return (await s.Apply(s.RecruiterEast, vacancy, candidate, sendLetter: false), email);
    }

    [Fact]
    public async Task Recruiter_plans_moves_and_cancels_and_everyone_is_told()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var (application, email) = await Candidate(s, vacancy, $"Співбесідний {s.Tag}");

        var options = await s.RecruiterEast.GetJson($"{Api}/applications/{application}/interview-options?days=14");
        var people = options["people"]!.AsArray();
        people.Where(p => p!["suggested"]!.GetValue<bool>()).Select(p => p!["userId"]!.GetValue<Guid>())
            .ShouldBe([s.ManagerUser.Id, s.RecruiterEastUser.Id], ignoreOrder: true);
        var slots = options["slots"]!.AsArray();
        Guid[] both = [s.ManagerUser.Id, s.RecruiterEastUser.Id];

        var response = await s.RecruiterEast.Post($"{Api}/applications/{application}/interviews", Body(slots[0]!, both));
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var id = (await s.RecruiterEast.Read<JsonNode>(response))["id"]!.GetValue<Guid>();
        await fx.Drain();
        (await Inbox(s.ManagerUser.Id, id)).ShouldBe(["recruiting.interview.scheduled"]);
        (await Letters(email)).ShouldBe(1);
        (await fx.Sql<long>($"select count(*) from notify.email_outbox where to_email = '{email}' and body like '%Внутрішня примітка%'")).ShouldBe(0);

        // Той самий час зайнятий для керівника: слота немає, конфлікт з іменем, свідоме рішення дозволено.
        var (second, _) = await Candidate(s, vacancy, $"Другий {s.Tag}");
        var after = await s.RecruiterEast.GetJson($"{Api}/applications/{second}/interview-options?days=14");
        after["slots"]!.AsArray().Select(x => x!["startsAt"]!.GetValue<DateTimeOffset>()).ShouldNotContain(slots[0]!["startsAt"]!.GetValue<DateTimeOffset>());
        var clash = await s.RecruiterEast.Post($"{Api}/applications/{second}/interviews", Body(slots[0]!, [s.ManagerUser.Id]));
        clash.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await clash.Content.ReadAsStringAsync()).ShouldContain("interview_conflict");
        (await s.RecruiterEast.Post($"{Api}/applications/{second}/interviews", Body(slots[0]!, [s.ManagerUser.Id], ignore: true))).StatusCode.ShouldBe(HttpStatusCode.Created);

        // Перенесення без керівника: він отримує «скасовано», решта — «змінено».
        (await s.RecruiterEast.Put($"{Api}/interviews/{id}", Body(slots[^1]!, [s.RecruiterEastUser.Id]))).EnsureSuccessStatusCode();
        await fx.Drain();
        (await Inbox(s.ManagerUser.Id, id)).ShouldBe(["recruiting.interview.cancelled", "recruiting.interview.scheduled"]);
        (await Inbox(s.RecruiterEastUser.Id, id)).ShouldBe(["recruiting.interview.moved", "recruiting.interview.scheduled"]);
        (await Letters(email)).ShouldBe(2);

        var ics = await (await s.Manager.Get($"{Api}/interviews/{id}/calendar")).Content.ReadAsStringAsync();
        ics.ShouldContain("SEQUENCE:1");
        (await s.RecruiterEast.Post($"{Api}/interviews/{id}/complete", new { attended = true })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await s.RecruiterEast.Post($"{Api}/interviews/{id}/cancel", new { reason = "Кандидат захворів" })).EnsureSuccessStatusCode();
        (await s.RecruiterEast.Post($"{Api}/interviews/{id}/cancel", new { reason = "Ще раз" })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Rejecting_the_candidate_cancels_the_planned_interview_without_a_second_letter()
    {
        var s = await Slice1Scenario.Create(fx);
        var (application, email) = await Candidate(s, await s.OpenVacancy(), $"Відмовний {s.Tag}");
        var slot = (await s.RecruiterEast.GetJson($"{Api}/applications/{application}/interview-options?days=14"))["slots"]![0]!;
        var id = (await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Post($"{Api}/applications/{application}/interviews", Body(slot, [s.ManagerUser.Id]))))["id"]!.GetValue<Guid>();
        await fx.Drain();
        await s.MoveOk(s.RecruiterEast, application, "rejected", sendLetter: false, rejectReason: "Не підійшов досвід");
        await fx.Drain();
        await fx.Drain();

        var row = (await s.Hr.GetJson($"{Api}/interviews?applicationId={application}")).AsArray().Single()!;
        row["status"]!.GetValue<string>().ShouldBe("cancelled");
        (await Inbox(s.ManagerUser.Id, id)).ShouldContain("recruiting.interview.cancelled");
        (await Letters(email)).ShouldBe(1);
        (await s.RecruiterEast.Post($"{Api}/applications/{application}/interviews", Body(slot, [s.ManagerUser.Id]))).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Scope_and_roles_are_respected()
    {
        var s = await Slice1Scenario.Create(fx);
        var (application, _) = await Candidate(s, await s.OpenVacancy(), $"Чужий {s.Tag}");
        var slot = (await s.RecruiterEast.GetJson($"{Api}/applications/{application}/interview-options?days=14"))["slots"]![0]!;
        (await s.RecruiterWest.Get($"{Api}/applications/{application}/interview-options")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await s.Manager.Post($"{Api}/applications/{application}/interviews", Body(slot, [s.ManagerUser.Id]))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        // Стороння людина не бачить кандидата, тож і запросити її не можна.
        var stranger = await fx.CreateUser("recruiter", ScopeKind.Subtree, s.Org.West);
        (await s.RecruiterEast.Post($"{Api}/applications/{application}/interviews", Body(slot, [stranger.Id]))).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await s.RecruiterEast.Post($"{Api}/applications/{application}/interviews", Body(slot, [s.ManagerUser.Id], format: "office", place: "")))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var id = (await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Post($"{Api}/applications/{application}/interviews", Body(slot, [s.ManagerUser.Id]))))["id"]!.GetValue<Guid>();
        (await s.RecruiterWest.GetJson($"{Api}/interviews")).AsArray().ShouldNotContain(i => i!["id"]!.GetValue<Guid>() == id);
        (await s.RecruiterWest.Get($"{Api}/interviews/{id}/calendar")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await s.RecruiterWest.Post($"{Api}/interviews/{id}/cancel", new { })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var mine = (await s.Manager.GetJson($"{Api}/interviews?mine=true")).AsArray().Single(i => i!["id"]!.GetValue<Guid>() == id)!;
        mine["canManage"]!.GetValue<bool>().ShouldBeFalse();
    }

    [Fact]
    public async Task Reminder_is_sent_once_for_the_appointed_time()
    {
        var s = await Slice1Scenario.Create(fx);
        var (application, _) = await Candidate(s, await s.OpenVacancy(), $"Нагадувальний {s.Tag}");
        var slot = (await s.RecruiterEast.GetJson($"{Api}/applications/{application}/interview-options?days=14"))["slots"]![0]!;
        var id = (await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Post($"{Api}/applications/{application}/interviews", Body(slot, [s.ManagerUser.Id]))))["id"]!.GetValue<Guid>();
        await fx.Drain();
        await fx.Exec($"update recruit.interview set starts_at = now() + interval '3 hours', ends_at = now() + interval '4 hours', created_at = now() - interval '2 days', updated_at = null where id = '{id}'");
        for (var i = 0; i < 2; i++)
        {
            await using var scope = fx.Factory.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IRecruitingJobs>().RemindInterviews();
            await fx.Drain();
        }
        (await Inbox(s.ManagerUser.Id, id)).ShouldBe(["recruiting.interview.reminder", "recruiting.interview.scheduled"]);
    }

    private async Task<List<string>> Inbox(Guid user, Guid interview) =>
        [.. (await fx.Sql<string>($"select coalesce(string_agg(split_part(dedupe_key, ':', 1), ',' order by dedupe_key), '') from notify.inbox_item where user_id = '{user}' and dedupe_key like '%{interview}%'"))
            .Split(',', StringSplitOptions.RemoveEmptyEntries)];

    private Task<long> Letters(string email) => fx.Sql<long>($"select count(*) from notify.email_outbox where to_email = '{email}'");
}
