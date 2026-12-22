using System.Net;
using System.Security.Claims;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Options;
using Hrm.Modules.Org.Domain;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>
/// Звільнення, виправлення після рев'ю: окремий скоуп на справу в джобі, наздоганяння закритих справ, довершення повернення облікового запису,
/// захист агрегатів від віднімання, область пошуку працівників, правила правки анкет, обліковий запис працівника вручну. Дані вигадані.
/// </summary>
public partial class OnboardingTests
{
    /// <summary>
    /// Справжня cookie-сесія BFF (без тестової схеми заголовків): квиток підписано ключами застосунку, вхід 30 хвилин тому, тож наступний запит
    /// перевіряє активність облікового запису (<c>SessionPolicy</c>, раз на 15 хвилин). Оновлений cookie клієнт не зберігає: кожен запит —
    /// як через 15+ хвилин після попередньої перевірки (чинна сесія скидається не пізніше ніж за 15 хвилин після вимкнення).
    /// </summary>
    private (WebApplicationFactory<Program> Factory, HttpClient Client) CookieSession(TestUser user)
    {
        var factory = fx.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(services => services.PostConfigure<AuthenticationOptions>(o =>
        {
            o.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
            o.DefaultAuthenticateScheme = CookieAuthenticationDefaults.AuthenticationScheme;
            o.DefaultChallengeScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        })));
        var options = factory.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(CookieAuthenticationDefaults.AuthenticationScheme);
        var properties = new AuthenticationProperties();
        SessionPolicy.OnSignIn(properties, DateTimeOffset.UtcNow.AddMinutes(-30));
        var identity = new ClaimsIdentity([new Claim("sub", user.Subject), new Claim("name", user.Name), new Claim("email", user.Email)],
            CookieAuthenticationDefaults.AuthenticationScheme, "name", "role");
        var ticket = options.TicketDataFormat.Protect(new AuthenticationTicket(new ClaimsPrincipal(identity), properties, CookieAuthenticationDefaults.AuthenticationScheme));
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false, HandleCookies = false });
        client.DefaultRequestHeaders.Add("Cookie", $"{options.Cookie.Name}={ticket}");
        return (factory, client);
    }

    [Fact]
    public async Task The_cookie_session_of_a_deactivated_leaver_is_rejected_with_401()
    {
        await using var w = await NewExitWorld();
        var l = await NewExitLeaver(w);
        await CreateExit(w, l, 2);
        var (factory, client) = CookieSession(l.User);
        await using (factory)
        using (client)
        {
            (await client.GetAsync($"{ExitApi}/my")).StatusCode.ShouldBe(HttpStatusCode.OK);
            await ExitJob(KyivAt(Today().AddDays(3), 0, 15));
            (await Count($"access.\"user\" where id = '{l.User.Id}' and not is_active")).ShouldBe(1);
            (await client.GetAsync($"{ExitApi}/my")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }
    }

    // ---- Джоба: збій однієї справи не зачіпає інших ----

    [Fact]
    public async Task A_failing_deactivation_of_one_case_leaves_the_other_cases_of_the_batch_separated_and_deactivated()
    {
        await using var w = await NewExitWorld();
        var leavers = new List<ExitLeaver>();
        var ids = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            var l = await NewExitLeaver(w);
            leavers.Add(l);
            ids.Add((await CreateExit(w, l, 2))["id"]!.GetValue<Guid>());
        }
        var at = KyivAt(Today().AddDays(3), 0, 15);

        await ExitJob(at, failFor: leavers[1].User.Id);
        foreach (var id in ids)
        {
            (await Count($"onboard.exit_case where id = '{id}' and status = 'separated'")).ShouldBe(1);
            (await Count($"onboard.exit_case_event where case_id = '{id}' and kind = 'separated'")).ShouldBe(1);
        }
        foreach (var i in new[] { 0, 2 })
        {
            (await Count($"access.\"user\" where id = '{leavers[i].User.Id}' and not is_active")).ShouldBe(1);
            (await Count($"onboard.exit_case where id = '{ids[i]}' and account_deactivated_by_case and account_deactivated_at is not null")).ShouldBe(1);
        }
        // Справа зі збоєм — «звільнено», але без позначки вимкнення: обліковий запис активний, а не навпаки.
        (await Count($"access.\"user\" where id = '{leavers[1].User.Id}' and is_active")).ShouldBe(1);
        (await Count($"onboard.exit_case where id = '{ids[1]}' and account_deactivated_at is null")).ShouldBe(1);

        // Наступний запуск довершує вимкнення, не дублюючи історії.
        await ExitJob(at.AddHours(1));
        (await Count($"access.\"user\" where id = '{leavers[1].User.Id}' and not is_active")).ShouldBe(1);
        (await Count($"onboard.exit_case_event where case_id = '{ids[1]}' and kind = 'separated'")).ShouldBe(1);
        (await Count($"onboard.exit_case_event where case_id = '{ids[1]}' and kind = 'account_deactivated'")).ShouldBe(1);
    }

    [Fact]
    public async Task A_case_closed_while_deactivation_was_off_is_caught_up_and_hr_was_asked_to_disable_access_by_hand()
    {
        await using var w = await NewExitWorld();
        var l = await NewExitLeaver(w);
        var id = (await CreateExit(w, l, 2))["id"]!.GetValue<Guid>();
        var at = KyivAt(Today().AddDays(3), 0, 15);
        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'offboarding.deactivate-account'");
        try
        {
            await ExitJob(at);
            (await Count($"onboard.exit_case where id = '{id}' and status = 'separated' and account_deactivated_at is null")).ShouldBe(1);
            // Тогл вимкнено: кадровику — «вимкніть доступ вручну».
            (await InboxKeys(w.Hr)).ShouldContain($"offboarding.hr-attention:{id}");
            await fx.Exec($"update onboard.exit_task set status = 'done' where case_id = '{id}'");
            await fx.Exec($"update onboard.exit_case set order_ack_at = now(), settlement_ack_at = now() where id = '{id}'");
            (await w.Hr.Post($"{ExitApi}/cases/{id}/close", new { })).EnsureSuccessStatusCode();
        }
        finally { await fx.Exec("update settings.feature_toggle set enabled = true where key = 'offboarding.deactivate-account'"); }

        (await Count($"access.\"user\" where id = '{l.User.Id}' and is_active")).ShouldBe(1);
        await ExitJob(at.AddHours(2));
        (await Count($"access.\"user\" where id = '{l.User.Id}' and not is_active and deactivation_ref = '{id}'")).ShouldBe(1);
        (await Count($"onboard.exit_case where id = '{id}' and status = 'closed' and account_deactivated_by_case")).ShouldBe(1);
        // Ще один запуск закриту справу вже не бере.
        await ExitJob(at.AddHours(3));
        (await Count($"onboard.exit_case_event where case_id = '{id}' and kind = 'account_deactivated'")).ShouldBe(1);
    }

    [Fact]
    public async Task A_reopened_case_whose_account_was_not_reactivated_is_finished_by_the_job()
    {
        await using var w = await NewExitWorld();
        var l = await NewExitLeaver(w);
        var id = (await CreateExit(w, l, 10))["id"]!.GetValue<Guid>();
        // Стан після збою між першим і другим збереженням правки: справа знову «в роботі», а позначка й вимкнення ще лишилися.
        await fx.Exec($"update access.\"user\" set is_active = false, deactivated_at = now(), deactivated_by_module = 'Offboarding', deactivation_ref = '{id}' where id = '{l.User.Id}'");
        await fx.Exec($"update onboard.exit_case set account_deactivated_at = now(), account_deactivated_by_case = true where id = '{id}'");

        await ExitJob();
        (await Count($"access.\"user\" where id = '{l.User.Id}' and is_active and deactivated_by_module is null")).ShouldBe(1);
        (await Count($"onboard.exit_case where id = '{id}' and status = 'in_progress' and account_deactivated_at is null and not account_deactivated_by_case")).ShouldBe(1);
        (await Count($"onboard.exit_case_event where case_id = '{id}' and kind = 'account_reactivated'")).ShouldBe(1);
        (await l.Client.Get($"{ExitApi}/my")).EnsureSuccessStatusCode();
    }

    // ---- Обліковий запис працівника: вручну, самодія, не знайдено ----

    [Fact]
    public async Task Hr_picks_the_leaver_account_by_hand_cannot_open_a_case_on_themselves_and_gets_an_inbox_item_when_access_must_be_disabled_by_hand()
    {
        await using var w = await NewExitWorld();
        // Особа без прив'язаного облікового запису (Q-33).
        var person = await w.Org.Person($"Безоблікова{Guid.NewGuid():N}"[..15], "Тест");
        var employment = await w.Org.Employ(person, w.Unit, Today().AddDays(-500));
        var created = await w.Hr.Post($"{ExitApi}/cases", new { employmentId = employment.Id, lastDay = Today().AddDays(10), managerUserId = w.ManagerUser.Id });
        created.StatusCode.ShouldBe(HttpStatusCode.Created);
        var card = await w.Hr.Read<JsonNode>(created);
        var id = card["id"]!.GetValue<Guid>();
        card["leaverUserId"].ShouldBeNull();
        (await InboxKeys(w.Hr)).ShouldContain($"offboarding.hr-attention:{id}");

        // Неіснуючий обліковий запис — 422; справжній — підставляється й у пункти працівника.
        var bad = await w.Hr.Put($"{ExitApi}/cases/{id}", new { version = card["version"]!.GetValue<long>(), lastDay = Today().AddDays(10), managerUserId = w.ManagerUser.Id, leaverUserId = Guid.NewGuid() });
        bad.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await bad.Code()).ShouldBe("user_not_found");
        var account = await fx.CreateUser("employee", ScopeKind.Own, null);
        var linked = await w.Hr.Read<JsonNode>(await w.Hr.Put($"{ExitApi}/cases/{id}", new
        {
            version = card["version"]!.GetValue<long>(), lastDay = Today().AddDays(10), managerUserId = w.ManagerUser.Id, leaverUserId = account.Id
        }));
        linked["leaverUserId"]!.GetValue<Guid>().ShouldBe(account.Id);
        linked["tasks"]!.AsArray().Where(t => t!["assigneeKind"]!.GetValue<string>() == "leaver").ShouldAllBe(t => t!["assigneeUserId"]!.GetValue<Guid>() == account.Id);
        // Без leaverUserId правка обліковий запис не скидає.
        var kept = await ExitUpdate(w.Hr, linked, Today().AddDays(11));
        kept["leaverUserId"]!.GetValue<Guid>().ShouldBe(account.Id);

        // Кадровик не заводить справу на себе: ні за особою, ні явним leaverUserId — 404.
        var hrUser = await fx.CreateUser("hr_admin", ScopeKind.Subtree, w.Dept.Id);
        var selfPerson = await w.Org.Person($"Кадровик{Guid.NewGuid():N}"[..12], "Тест");
        var selfEmployment = await w.Org.Employ(selfPerson, w.Unit, Today().AddDays(-500));
        await fx.Exec($"update access.\"user\" set employee_id = '{selfPerson.Id}' where id = '{hrUser.Id}'");
        var hr = fx.ClientFor(hrUser);
        (await hr.Post($"{ExitApi}/cases", new { employmentId = selfEmployment.Id, lastDay = Today().AddDays(5) })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var other = await w.Org.Employ(await w.Org.Person($"Інший{Guid.NewGuid():N}"[..10], "Тест"), w.Unit, Today().AddDays(-500));
        (await hr.Post($"{ExitApi}/cases", new { employmentId = other.Id, lastDay = Today().AddDays(5), leaverUserId = hrUser.Id })).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Обліковий запис справи зник з Access: після останнього дня — позначка й вхідна дія «вимкніть доступ вручну».
        var l = await NewExitLeaver(w);
        var gone = (await CreateExit(w, l, 2))["id"]!.GetValue<Guid>();
        await fx.Exec($"update onboard.exit_case set leaver_user_id = '{Guid.NewGuid()}' where id = '{gone}'");
        await ExitJob(KyivAt(Today().AddDays(3), 0, 15));
        (await Count($"onboard.exit_case where id = '{gone}' and status = 'separated' and account_issue = 'user_not_found' and account_deactivated_at is null")).ShouldBe(1);
        (await ExitCard(w.Hr, gone))["accountIssue"]!.GetValue<string>().ShouldBe("user_not_found");
        (await InboxKeys(w.Hr)).ShouldContain($"offboarding.hr-attention:{gone}");
    }

    // ---- Пошук працівників: лише в області кадровика ----

    [Fact]
    public async Task People_search_returns_only_people_employed_in_the_departments_of_the_callers_scope()
    {
        await using var w = await NewExitWorld();
        var l = await NewExitLeaver(w);
        var query = Uri.EscapeDataString(l.Person.LastName);
        (await w.Hr.GetJson($"{ExitApi}/people?q={query}")).AsArray().Select(h => h!["personId"]!.GetValue<Guid>()).ShouldContain(l.Person.Id);
        (await w.ForeignHr.GetJson($"{ExitApi}/people?q={query}")).AsArray().ShouldBeEmpty();
        (await w.Hrbp.Get($"{ExitApi}/people?q={query}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    // ---- Анкети: правка лише тим, хто подав, і до кінця останнього дня ----

    [Fact]
    public async Task Interview_answers_are_edited_only_by_whoever_submitted_them_and_only_until_the_end_of_the_last_day()
    {
        await using var w = await NewExitWorld();
        var secondHrbp = fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.Subtree, w.Dept.Id));
        object Spoken(string mode = "conversation") => new { formCode = "exit-leaver", mode, answers = LeaverAnswers };

        // До останнього дня: працівник править власну анкету; HRBP поверх неї відповідей не вносить.
        var l = await NewExitLeaver(w);
        var open = (await CreateExit(w, l, 5))["id"]!.GetValue<Guid>();
        (await l.Client.Post($"{ExitApi}/my/interview", new { declined = false, answers = LeaverAnswers })).EnsureSuccessStatusCode();
        (await l.Client.Post($"{ExitApi}/my/interview", new { declined = false, answers = LeaverAnswers, comment = "Вигадано: правка" })).EnsureSuccessStatusCode();
        var over = await w.Hrbp.Post($"{ExitApi}/cases/{open}/interview", Spoken());
        over.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await over.Code()).ShouldBe("interview_exists");
        (await Count($"onboard.exit_interview where case_id = '{open}' and author_user_id = '{l.User.Id}' and entered_by_user_id is null and mode = 'self'")).ShouldBe(1);

        // Відповіді, внесені HRBP: править лише він, а працівник — ні.
        var l2 = await NewExitLeaver(w);
        var entered = (await CreateExit(w, l2, 5))["id"]!.GetValue<Guid>();
        (await w.Hrbp.Post($"{ExitApi}/cases/{entered}/interview", Spoken())).EnsureSuccessStatusCode();
        (await secondHrbp.Post($"{ExitApi}/cases/{entered}/interview", Spoken("paper"))).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await l2.Client.Post($"{ExitApi}/my/interview", new { declined = false, answers = LeaverAnswers })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await w.Hrbp.Post($"{ExitApi}/cases/{entered}/interview", Spoken("paper"))).EnsureSuccessStatusCode();
        (await Count($"onboard.exit_interview where case_id = '{entered}' and author_user_id = '{l2.User.Id}' and mode = 'paper'")).ShouldBe(1);

        // Після останнього дня: перше внесення можливе, правка — ні (навіть тим самим HRBP).
        var late = (await CreateExit(w, await NewExitLeaver(w), -1))["id"]!.GetValue<Guid>();
        (await w.Hrbp.Post($"{ExitApi}/cases/{late}/interview", Spoken())).EnsureSuccessStatusCode();
        (await w.Hrbp.Post($"{ExitApi}/cases/{late}/interview", Spoken("paper"))).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        // Одночасні перші подання тієї самої анкети: одне проходить, друге — 409, а не 500.
        var race = (await CreateExit(w, await NewExitLeaver(w), 5))["id"]!.GetValue<Guid>();
        var results = await Task.WhenAll(w.Hrbp.Post($"{ExitApi}/cases/{race}/interview", Spoken()), secondHrbp.Post($"{ExitApi}/cases/{race}/interview", Spoken()));
        results.Count(r => r.IsSuccessStatusCode).ShouldBe(1);
        results.Count(r => r.StatusCode == HttpStatusCode.Conflict).ShouldBe(1);
    }

    // ---- Агрегати: доповнення підрозділу, причини в межах категорії, середні ----

    private async Task<Guid> SeparatedExit(ExitWorld w, string category, string code, StaffingUnit? unit = null, bool interview = false)
    {
        var l = await NewExitLeaver(w, unit: unit);
        var id = (await CreateExit(w, l, -1, category))["id"]!.GetValue<Guid>();
        (await w.Hr.Put($"{ExitApi}/cases/{id}/reason", new { category, code })).EnsureSuccessStatusCode();
        if (interview) (await l.Client.Post($"{ExitApi}/my/interview", new { declined = false, answers = LeaverAnswers })).EnsureSuccessStatusCode();
        return id;
    }

    [Fact]
    public async Task A_department_slice_is_hidden_while_the_rest_of_the_scope_is_small_so_it_cannot_be_derived_by_subtraction()
    {
        await using var w = await NewExitWorld();
        var sub = await w.Org.Dept("Дочірній Звільнення", w.Dept);
        var subUnit = await w.Org.Unit(sub, w.Pos, 10m);
        for (var i = 0; i < 6; i++) await SeparatedExit(w, "voluntary", "pay", subUnit);
        await SeparatedExit(w, "voluntary", "pay");
        await ExitJob();
        var month = $"period=month&from={Today().AddDays(-1):yyyy-MM-dd}";

        // Без фільтра: 7 видимих; із фільтром: 6 видно було б, але тоді 7 − 6 = 1 справа поза підрозділом.
        (await w.Hrbp.GetJson($"{ExitApi}/analytics?{month}"))["total"]!.GetValue<int>().ShouldBe(7);
        var slice = await w.Hrbp.GetJson($"{ExitApi}/analytics?{month}&departmentId={sub.Id}");
        slice["suppressed"]!.GetValue<bool>().ShouldBeTrue();
        slice["total"].ShouldBeNull();

        // Коли й доповнення не менше порогу, зріз видно.
        for (var i = 0; i < 4; i++) await SeparatedExit(w, "voluntary", "pay");
        await ExitJob();
        var visible = await w.Hrbp.GetJson($"{ExitApi}/analytics?{month}&departmentId={sub.Id}");
        visible["suppressed"]!.GetValue<bool>().ShouldBeFalse();
        visible["total"]!.GetValue<int>().ShouldBe(6);
    }

    [Fact]
    public async Task Reasons_are_suppressed_within_their_category_and_scale_averages_need_enough_answers()
    {
        await using var w = await NewExitWorld();
        var interviewed = new List<Guid>();
        for (var i = 0; i < 6; i++) interviewed.Add(await SeparatedExit(w, "voluntary", "pay", interview: i < 5));
        await SeparatedExit(w, "voluntary", "career");
        for (var i = 0; i < 5; i++) await SeparatedExit(w, "involuntary", "redundancy");
        // Одна анкета без відповіді на «розвиток»: на це питання лише 4 відповіді.
        await fx.Exec($"update onboard.exit_interview set answers = answers - 'growth' where case_id = '{interviewed[0]}'");
        await ExitJob();

        var stats = await w.Hrbp.GetJson($"{ExitApi}/analytics?period=month&from={Today().AddDays(-1):yyyy-MM-dd}");
        stats["total"]!.GetValue<int>().ShouldBe(12);
        stats["byCategory"]!["voluntary"]!["value"]!.GetValue<int>().ShouldBe(7);
        stats["byCategory"]!["involuntary"]!["value"]!.GetValue<int>().ShouldBe(5);
        // career (1) прихована, а pay ховається разом із нею, бо інакше career = voluntary − pay; redundancy в іншій категорії лишається.
        var reasons = stats["byReason"]!;
        reasons["career"]!["suppressed"]!.GetValue<bool>().ShouldBeTrue();
        reasons["pay"]!["suppressed"]!.GetValue<bool>().ShouldBeTrue();
        reasons["redundancy"]!["value"]!.GetValue<int>().ShouldBe(5);

        stats["interviews"]!["value"]!.GetValue<int>().ShouldBe(5);
        var scores = stats["scores"]!.AsArray();
        var growth = scores.Single(x => x!["key"]!.GetValue<string>() == "growth")!;
        growth["suppressed"]!.GetValue<bool>().ShouldBeTrue();
        growth["average"].ShouldBeNull();
        scores.Single(x => x!["key"]!.GetValue<string>() == "tasks")!["average"]!.GetValue<decimal>().ShouldBe(3m);
    }
}
