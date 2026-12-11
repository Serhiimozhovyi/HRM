using System.Net;
using System.Text.Json.Nodes;

namespace Hrm.IntegrationTests;

/// <summary>
/// Наскрізний API-сценарій психології, зріз 2 (TDD candidate-assessments, «Наскрізно»): вакансія → заявка → psych_check → черга психолога → картка
/// «умовно» з коментарем → передача → рекрутер бачить висновок → офер 422 → керівник приймає відповідальність → офер → журнал психолога. Дані вигадані.
/// </summary>
[Collection("hrm")]
public class PsychSlice2EndToEnd(HrmFixture fx) : IAsyncLifetime
{
    private readonly PsychHarness _psych = new(fx);
    private Guid? _application;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        if (_application is { } id) await fx.Exec($"update recruit.application set status = 'Withdrawn' where id = '{id}' and status = 'Active'");
    }

    private static async Task<JsonNode> Ok(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.ShouldBeTrue($"{(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    [Fact]
    public async Task Candidate_goes_from_the_psychologist_queue_to_an_offer_under_the_managers_responsibility()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy(headcount: 2);
        var candidate = await s.NewCandidate(s.RecruiterEast, $"Наскрізний{s.Tag} Кандидат");
        var application = await s.Apply(s.RecruiterEast, vacancy, candidate, sendLetter: false);
        _application = application;
        await s.MoveOk(s.RecruiterEast, application, "psych_check", sendLetter: false);
        // Черга — 200 найстаріших: зсуваємо вхід на етап, щоб заявка гарантовано була в ній.
        await fx.Exec($"update recruit.application set stage_entered_at = stage_entered_at - interval '3650 days' where id = '{application}'");

        var p = await _psych.NewPsychologist();
        const string b = PsychHarness.Base + "/assessments";
        (await Ok(await p.Client.Get($"{b}/queue"))).AsArray().ShouldContain(r => r!["applicationId"]!.GetValue<Guid>() == application);
        var heldOn = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime).AddDays(-1);
        var card = await Ok(await p.Client.Post(b, new { applicationId = application, activityType = "diagnostics", heldOn = heldOn.ToString("yyyy-MM-dd"), consent = new { source = "psychologist_written" } }));
        var id = card["id"]!.GetValue<Guid>();
        card = await Ok(await p.Client.Put($"{b}/{id}/comment", new { comment = "ТЕСТ-КОМЕНТАР-НАСКРІЗНИЙ", version = card["version"]!.GetValue<uint>() }));
        card = await Ok(await p.Client.Put($"{b}/{id}", new { conclusion = "conditional", version = card["version"]!.GetValue<uint>() }));
        card = await Ok(await p.Client.Post($"{b}/{id}/finalize", new { version = card["version"]!.GetValue<uint>() }));
        card["status"]!.GetValue<string>().ShouldBe("final");

        var hiring = await Ok(await s.RecruiterEast.Get($"/api/v1/recruiting/applications/{application}"));
        var item = hiring["psychConclusion"]!["items"]!.AsArray().Single()!;
        item["conclusion"]!.GetValue<string>().ShouldBe("conditional");
        hiring.ToJsonString().ShouldNotContain("ТЕСТ-КОМЕНТАР-НАСКРІЗНИЙ");

        var blocked = await s.Move(s.RecruiterEast, application, "offer", sendLetter: false);
        blocked.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await blocked.Code()).ShouldBe("psych_responsibility_required");

        await Ok(await s.Manager.Post($"/api/v1/recruiting/applications/{application}/psych-conclusion/accept-responsibility",
            new { assessmentId = id, revision = item["revision"]!.GetValue<int>() }));
        await s.MoveOk(s.RecruiterEast, application, "offer", sendLetter: false);

        // Журнал психолога: хто з рекрутингу дивився висновок, перевіряв перехід і прийняв відповідальність.
        var log = (await Ok(await p.Client.Get($"{PsychHarness.Base}/access-log?entityId={id}&entityType=assessment"))).AsArray();
        bool Has(string action, Guid user, string name) => log.Any(r => r!["action"]!.GetValue<string>() == action && r["staffKind"]!.GetValue<string>() == "recruiting"
                                                                       && r["userId"]!.GetValue<Guid>() == user && r["userName"]!.GetValue<string>() == name);
        Has("view_status", s.RecruiterEastUser.Id, s.RecruiterEastUser.Name).ShouldBeTrue();
        Has("transition_check", s.RecruiterEastUser.Id, s.RecruiterEastUser.Name).ShouldBeTrue();
        Has("accept_responsibility", s.ManagerUser.Id, s.ManagerUser.Name).ShouldBeTrue();
    }
}
