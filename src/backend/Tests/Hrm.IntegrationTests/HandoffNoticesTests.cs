using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>Наступний виконавець дізнається про свою чергу: рішення керівника, висновок СБ, подана й погоджена заявка. Дані вигадані.</summary>
[Collection("hrm")]
public class HandoffNoticesTests(HrmFixture fx)
{
    private const string Api = "/api/v1/recruiting";

    private Task<int> Notices(Guid user, string code, string link) => fx.Sql<int>(
        $"select count(*)::int as \"Value\" from notify.inbox_item where user_id = '{user}' and dedupe_key like '{code}:%' and link = '{link}'");

    [Fact]
    public async Task Manager_decision_and_security_conclusion_reach_the_next_person_without_names_or_the_verdict()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var name = $"Передавальний{s.Tag}";
        var application = await s.Apply(s.RecruiterEast, vacancy, await s.NewCandidate(s.RecruiterEast, $"{name} Кандидат"), sendLetter: false);
        await s.MoveOk(s.RecruiterEast, application, "manager_interview", sendLetter: false);
        var link = $"/recruiting/applications/{application}";

        (await s.Manager.Post($"{Api}/applications/{application}/decision", new { decision = "approve", comment = "Вигаданий коментар рішення" })).EnsureSuccessStatusCode();
        await fx.Drain();
        (await Notices(s.RecruiterEastUser.Id, "application.manager-decided", link)).ShouldBe(1);
        (await Notices(s.ManagerUser.Id, "application.manager-decided", link)).ShouldBe(0);

        var security = await fx.CreateUser("security", ScopeKind.All, null);
        (await fx.ClientFor(security).Post($"{Api}/applications/{application}/security-check", new { conclusion = "not_recommended", comment = "Вигадана причина СБ" })).EnsureSuccessStatusCode();
        await fx.Drain();
        (await Notices(s.RecruiterEastUser.Id, "application.security-checked", link)).ShouldBe(1);
        (await Notices(s.ManagerUser.Id, "application.security-checked", link)).ShouldBe(1);
        (await Notices(security.Id, "application.security-checked", link)).ShouldBe(0);

        var texts = await fx.Sql<string>($"select string_agg(title || ' ' || body, ' ') as \"Value\" from notify.inbox_item where link = '{link}' and dedupe_key like 'application.%ed:%'");
        foreach (var secret in new[] { name, "Вигадан", "not_recommended", "approve", "е рекомендовано" }) texts.ShouldNotContain(secret);
    }

    [Fact]
    public async Task Submitted_requisition_reaches_the_approver_but_not_the_author_and_the_opened_vacancy_reaches_the_recruiter()
    {
        var s = await Slice1Scenario.Create(fx);
        var approver = await fx.CreateUser("hr_admin", ScopeKind.Subtree, s.Org.Sales);
        var foreign = await fx.CreateUser("hr_admin", ScopeKind.Subtree, s.Org.West);
        var vacancy = await s.OpenVacancy();
        await fx.Drain();
        var requisition = await fx.Sql<Guid>($"select requisition_id as \"Value\" from recruit.vacancy where id = '{vacancy}'");
        var link = $"/recruiting/requisitions/{requisition}";
        (await Notices(approver.Id, "requisition.submitted", link)).ShouldBe(1);
        (await Notices(s.RecruiterEastUser.Id, "requisition.submitted", link)).ShouldBe(1);
        (await Notices(foreign.Id, "requisition.submitted", link)).ShouldBe(0);
        (await Notices(s.ManagerUser.Id, "requisition.submitted", link)).ShouldBe(0);
        (await Notices(s.RecruiterEastUser.Id, "vacancy.opened", $"/recruiting/vacancies/{vacancy}")).ShouldBe(1);

        // Картка заявки веде на вакансію.
        (await s.Manager.Read<JsonNode>(await s.Manager.Get($"{Api}/requisitions/{requisition}")))["vacancyId"]!.GetValue<Guid>().ShouldBe(vacancy);
    }
}
