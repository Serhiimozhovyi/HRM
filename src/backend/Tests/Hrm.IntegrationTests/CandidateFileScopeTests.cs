using System.Net;
using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>
/// A-7 (аудит вимог §3): файл кандидата за прямим id віддається лише тому, хто бачить хоча б один найм кандидата у своїй області.
/// Керівник бачить картки й файли кандидатів усіх вакансій свого підрозділу (Q-283), чужого підрозділу — ні (404).
/// </summary>
[Collection("hrm")]
public class CandidateFileScopeTests(HrmFixture fx)
{
    private const string Api = "/api/v1/recruiting";

    private static string File(Guid id) => $"/api/v1/files/{id}";

    [Fact]
    public async Task A_manager_of_another_vacancy_in_the_same_department_gets_the_file_and_a_manager_of_another_department_gets_404()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var candidate = await s.NewCandidate(s.RecruiterEast, "Вигаданий Кандидат Схід");
        await s.Apply(s.RecruiterEast, vacancy, candidate);
        var file = await s.UploadResume(s.RecruiterEast, candidate, "east");

        // Керівник того самого підрозділу, але не автор заявки на цю вакансію (Q-283: перегляд у межах підрозділу дозволено).
        var eastManager = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, s.Org.East));
        (await eastManager.Get($"{Api}/candidates/{candidate}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await eastManager.Get(File(file))).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Керівник і рекрутер іншого підрозділу: прямий id файлу — 404, як для неіснуючого.
        var westManager = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, s.Org.West));
        (await westManager.Get($"{Api}/candidates/{candidate}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await westManager.Get(File(file))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await s.RecruiterWest.Get(File(file))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await s.RecruiterWest.Get(File(Guid.NewGuid()))).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Відмова не пише рядок у журнал доступу; успішне завантаження — пише.
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from audit.access_log where entity_id = '{file}'")).ShouldBe(1);
    }

    [Fact]
    public async Task After_a_merge_the_file_follows_the_target_and_a_foreign_department_still_gets_404()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy1 = await s.OpenVacancy();
        var vacancy2 = await s.OpenVacancy();
        var a = await s.NewCandidate(s.RecruiterEast, "Вигаданий Основний");
        var b = await s.NewCandidate(s.RecruiterEast, "Вигаданий Дублікат");
        await s.Apply(s.RecruiterEast, vacancy1, a);
        await s.Apply(s.RecruiterEast, vacancy2, b);
        var fileA = await s.UploadResume(s.RecruiterEast, a, "a");
        var fileB = await s.UploadResume(s.RecruiterEast, b, "b");

        (await s.RecruiterEast.Post($"{Api}/candidates/{a}/merge", new { sourceId = b })).EnsureSuccessStatusCode();

        // Свій підрозділ бачить обидва файли; власника беремо з прив'язки candidate_file, а не з owner_id у Files.
        (await s.RecruiterEast.Get(File(fileA))).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await s.RecruiterEast.Get(File(fileB))).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await fx.Sql<Guid>($"select candidate_id as \"Value\" from recruit.candidate_file where file_id = '{fileB}'")).ShouldBe(a);

        // Чужий підрозділ — 404 і до злиття не мав доступу, і після нього.
        foreach (var file in new[] { fileA, fileB })
            (await s.RecruiterWest.Get(File(file))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_merge_of_a_foreign_department_duplicate_needs_a_scope_over_both_and_then_opens_the_shared_cv_to_both_departments()
    {
        var s = await Slice1Scenario.Create(fx);
        var east = await s.OpenVacancy();
        var west = await s.OpenVacancy(west: true);
        var a = await s.NewCandidate(s.RecruiterEast, "Вигаданий Схід");
        var b = await s.NewCandidate(s.RecruiterWest, "Вигаданий Захід");
        await s.Apply(s.RecruiterEast, east, a);
        await s.Apply(s.RecruiterWest, west, b);
        var fileB = await s.UploadResume(s.RecruiterWest, b, "west");

        // До злиття рекрутер Сходу файлу Заходу не бачить і об'єднати сам не може (область не покриває обидва).
        (await s.RecruiterEast.Get(File(fileB))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await s.RecruiterEast.Post($"{Api}/candidates/{a}/merge", new { sourceId = b })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await s.RecruiterEast.Get(File(fileB))).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Злиття областю «все»: кандидат один, тож спільне резюме бачать обидва підрозділи — задумано (аудит A-7).
        (await s.Hr.Post($"{Api}/candidates/{a}/merge", new { sourceId = b })).EnsureSuccessStatusCode();
        (await s.RecruiterEast.Get(File(fileB))).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await s.RecruiterWest.Get(File(fileB))).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Третій підрозділ без найму кандидата — 404.
        var hq = fx.ClientFor(await fx.CreateUser("recruiter", ScopeKind.Subtree, s.Org.Hr));
        (await hq.Get(File(fileB))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}
