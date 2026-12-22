using System.Net;
using System.Text.Json.Nodes;

namespace Hrm.IntegrationTests;

/// <summary>Аналітика підбору (БВ-19) і звіт керівнику (БВ-20): числа за вакансією, область видимості, відсутність ПІБ кандидатів.</summary>
[Collection("hrm")]
public class RecruitingAnalyticsTests(HrmFixture fx)
{
    private const string Api = "/api/v1/recruiting";

    [Fact]
    public async Task Counts_funnel_sources_recruiters_and_vacancies_of_the_filtered_vacancy()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy(headcount: 2);
        var ids = new List<Guid>();
        for (var i = 0; i < 4; i++)
        {
            var candidate = await s.NewCandidate(s.RecruiterEast, $"Аналітичний {i} {s.Tag}", Slice1Scenario.UniqueEmail());
            ids.Add(await s.Apply(s.RecruiterEast, vacancy, candidate, sendLetter: false));
        }
        await s.MoveOk(s.RecruiterEast, ids[0], "screening", sendLetter: false);
        await s.MoveOk(s.RecruiterEast, ids[0], "manager_interview", sendLetter: false);
        await s.MoveOk(s.RecruiterEast, ids[1], "hr_interview", sendLetter: false);
        await s.MoveOk(s.RecruiterEast, ids[2], "rejected", sendLetter: false, rejectReason: "Секретна причина");

        var response = await s.Hr.Get($"{Api}/analytics?vacancyId={vacancy}");
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, text);
        text.ShouldNotContain("Аналітичний");
        text.ShouldNotContain("Секретна причина");
        var r = JsonNode.Parse(text)!;

        var sum = r["summary"]!;
        (sum["applications"]!.GetValue<int>(), sum["relevant"]!.GetValue<int>(), sum["rejected"]!.GetValue<int>(), sum["activeNow"]!.GetValue<int>())
            .ShouldBe((4, 2, 1, 3));
        int Reached(string code) => r["stages"]!.AsArray().Single(x => x!["code"]!.GetValue<string>() == code)!["reached"]!.GetValue<int>();
        // Другий кандидат пропустив скринінг, але пройшов його за змістом.
        (Reached("received"), Reached("screening"), Reached("hr_interview"), Reached("manager_interview"), Reached("hired")).ShouldBe((4, 2, 2, 1, 0));
        r["sources"]!.AsArray().Sum(x => x!["applications"]!.GetValue<int>()).ShouldBe(4);
        var recruiter = r["recruiters"]!.AsArray().ShouldHaveSingleItem()!;
        recruiter["userId"]!.GetValue<Guid>().ShouldBe(s.RecruiterEastUser.Id);
        recruiter["moves"]!.GetValue<int>().ShouldBe(4);
        r["vacancies"]!.AsArray().ShouldHaveSingleItem()!["awaitingDecision"]!.GetValue<int>().ShouldBe(1);

        (await s.Manager.Post($"{Api}/applications/{ids[0]}/decision", new { decision = "approve", comment = (string?)null })).EnsureSuccessStatusCode();
        var after = (await s.Manager.GetJson($"{Api}/analytics?vacancyId={vacancy}"))["vacancies"]![0]!;
        (after["approved"]!.GetValue<int>(), after["awaitingDecision"]!.GetValue<int>()).ShouldBe((1, 0));
    }

    [Fact]
    public async Task Recruiter_of_another_department_sees_nothing_and_bad_period_is_rejected()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        await s.Apply(s.RecruiterEast, vacancy, await s.NewCandidate(s.RecruiterEast, $"Чужий {s.Tag}", Slice1Scenario.UniqueEmail()), sendLetter: false);

        var r = await s.RecruiterWest.GetJson($"{Api}/analytics?vacancyId={vacancy}");
        r["summary"]!["applications"]!.GetValue<int>().ShouldBe(0);
        r["vacancies"]!.AsArray().ShouldBeEmpty();
        r["vacancyOptions"]!.AsArray().Select(x => x!["id"]!.GetValue<Guid>()).ShouldNotContain(vacancy);

        (await s.Hr.Get($"{Api}/analytics?from=2026-12-02&to=2026-12-01")).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await s.Hr.Get($"{Api}/analytics?from=2020-01-01&to=2026-12-01")).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }
}
