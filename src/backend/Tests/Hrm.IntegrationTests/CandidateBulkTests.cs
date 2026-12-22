using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Hrm.IntegrationTests;

/// <summary>
/// Масові дії над кандидатами: вибір за id й за умовою, ліміт, часткові помилки, журнал операції, резерв (TDD «API для інтерфейсу найму», PR 2).
/// Усі дані вигадані.
/// </summary>
[Collection("hrm")]
public class CandidateBulkTests(HrmFixture fx) : IAsyncLifetime
{
    private const string Api = "/api/v1/recruiting";
    private readonly List<string> _emails = [];

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var email in _emails)
            await fx.Exec($"delete from notify.email_outbox where to_email = '{email}'");
        await fx.Exec("update settings.setting set value = '500' where key = 'recruiting.bulk-max'");
        await fx.Exec("update settings.feature_toggle set enabled = true where key = 'recruiting.bulk'");
    }

    private static string NewKey() => $"bulk-{Guid.NewGuid():N}";

    private static async Task<HttpResponseMessage> Bulk(ApiClient client, object body, string? key = null)
    {
        await client.EnsureAntiforgery();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Api}/candidates/bulk")
        {
            Content = JsonContent.Create(body, options: ApiClient.Json)
        };
        if (key != string.Empty) request.Headers.Add("Idempotency-Key", key ?? NewKey());
        return await client.Http.SendAsync(request);
    }

    private static async Task<JsonNode> Json(HttpResponseMessage response) => JsonNode.Parse(await response.Content.ReadAsStringAsync())!;

    private async Task<List<Guid>> Candidates(Slice1Scenario s, int count)
    {
        var ids = new List<Guid>();
        for (var i = 0; i < count; i++)
        {
            var email = Slice1Scenario.UniqueEmail("bk");
            _emails.Add(email);
            ids.Add(await s.NewCandidate(s.RecruiterEast, $"Масовий{s.Tag} Кандидат{i}", email));
        }
        return ids;
    }

    private static JsonNode Item(JsonNode result, Guid id) =>
        result["items"]!.AsArray().Single(i => i!["id"]!.GetValue<Guid>() == id)!;

    // ---- add_to_vacancy ----

    [Fact]
    public async Task Bulk_hire_is_blocked_without_an_accepted_offer()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var ids = await Candidates(s, 1);
        await s.Apply(s.RecruiterEast, vacancy, ids[0], sendLetter: false);
        await fx.Exec("update settings.feature_toggle set enabled = true where key = 'recruiting.offer'");
        try
        {
            var result = await Json(await Bulk(s.RecruiterEast, new
            {
                action = "move_stage", selection = new { ids }, @params = new { vacancyId = vacancy, stage = "hired", sendLetter = false }
            }));
            Item(result, ids[0])["code"]!.GetValue<string>().ShouldBe("offer_not_accepted");
        }
        finally { await fx.Exec("update settings.feature_toggle set enabled = false where key = 'recruiting.offer'"); }
    }

    [Fact]
    public async Task Add_to_vacancy_reports_every_candidate_and_one_failure_does_not_stop_the_rest()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var ids = await Candidates(s, 10);
        // Троє вже на вакансії: для них дія має дати application_exists.
        foreach (var id in ids.Take(3)) await s.Apply(s.RecruiterEast, vacancy, id, sendLetter: false);

        var response = await Bulk(s.RecruiterEast, new
        {
            action = "add_to_vacancy", selection = new { ids }, @params = new { vacancyId = vacancy, sendLetter = false }
        });

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var result = await Json(response);
        result["total"]!.GetValue<int>().ShouldBe(10);
        result["succeeded"]!.GetValue<int>().ShouldBe(7);
        result["failed"]!.GetValue<int>().ShouldBe(3);
        foreach (var id in ids.Take(3))
        {
            Item(result, id)["ok"]!.GetValue<bool>().ShouldBeFalse();
            Item(result, id)["code"]!.GetValue<string>().ShouldBe("application_exists");
        }
        foreach (var id in ids.Skip(3)) Item(result, id)["code"]!.GetValue<string>().ShouldBe("ok");
        // Результат без ПІБ і контактів.
        (await response.Content.ReadAsStringAsync()).ShouldNotContain($"Масовий{s.Tag}");

        var operationId = result["operationId"]!.GetValue<Guid>();
        (await fx.Sql<int>($"select count(*)::int from recruit.application where bulk_operation_id = '{operationId}'")).ShouldBe(7);
        (await fx.Sql<int>($"select count(*)::int from recruit.stage_transition where bulk_operation_id = '{operationId}'")).ShouldBe(7);
        (await fx.Sql<string>($"select status from recruit.bulk_operation where id = '{operationId}'")).ShouldBe("done");

        var operation = await Json(await s.RecruiterEast.Get($"{Api}/bulk-operations/{operationId}"));
        operation["succeeded"]!.GetValue<int>().ShouldBe(7);
        operation["failed"]!.GetValue<int>().ShouldBe(3);
        operation["selectionKind"]!.GetValue<string>().ShouldBe("ids");
        operation["byUserId"]!.GetValue<Guid>().ShouldBe(s.RecruiterEastUser.Id);
    }

    [Fact]
    public async Task A_foreign_candidate_and_a_random_id_give_the_same_not_found_item()
    {
        var s = await Slice1Scenario.Create(fx);
        var eastVacancy = await s.OpenVacancy();
        var westVacancy = await s.OpenVacancy(west: true);
        var foreign = await s.NewCandidate(s.RecruiterEast, $"Чужий{s.Tag} Запис");
        await s.Apply(s.RecruiterEast, eastVacancy, foreign, sendLetter: false);
        var random = Guid.NewGuid();

        var response = await Bulk(s.RecruiterWest, new
        {
            action = "add_to_vacancy", selection = new { ids = new[] { foreign, random } },
            @params = new { vacancyId = westVacancy, sendLetter = false }
        });

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var result = await Json(response);
        var a = Item(result, foreign);
        var b = Item(result, random);
        a["ok"]!.GetValue<bool>().ShouldBeFalse();
        a["code"]!.GetValue<string>().ShouldBe("not_found");
        b["code"]!.GetValue<string>().ShouldBe(a["code"]!.GetValue<string>());
        // Текст коду — один раз у messages, а не в рядку (ліміт збереженої відповіді Idempotency-Key).
        a["message"].ShouldBeNull();
        result["messages"]!["not_found"]!.GetValue<string>().ShouldNotBeNullOrEmpty();
        result["messages"]!.AsObject().ShouldNotContainKey("ok");
        (await fx.Sql<int>($"select count(*)::int from recruit.application where candidate_id = '{foreign}'")).ShouldBe(1);
    }

    [Fact]
    public async Task A_letter_is_queued_once_for_each_moved_candidate_and_not_for_failures()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var ids = await Candidates(s, 3);
        var apps = new List<Guid>();
        foreach (var id in ids.Take(2)) apps.Add(await s.Apply(s.RecruiterEast, vacancy, id, sendLetter: false));

        const string Count = "select count(*)::int from platform.outbox_message where type = 'recruiting.application-stage-changed' and payload->>'ApplicationId' = '{0}'";
        var before = new Dictionary<Guid, int>();
        foreach (var application in apps) before[application] = await fx.Sql<int>(string.Format(Count, application));

        var response = await Bulk(s.RecruiterEast, new
        {
            action = "move_stage", selection = new { ids },
            @params = new { vacancyId = vacancy, stage = "screening", sendLetter = true }
        });

        var result = await Json(response);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, result.ToJsonString());
        result["succeeded"]!.GetValue<int>().ShouldBe(2);
        Item(result, ids[2])["code"]!.GetValue<string>().ShouldBe("application_not_found");
        foreach (var application in apps)
        {
            (await fx.Sql<int>(string.Format(Count, application))).ShouldBe(before[application] + 1);
            (await fx.Sql<string>($"select stage_code from recruit.application where id = '{application}'")).ShouldBe("screening");
        }
    }

    [Fact]
    public async Task Move_stage_to_rejected_needs_a_reason_and_a_closed_application_cannot_be_moved()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var ids = await Candidates(s, 2);
        var apps = new List<Guid>();
        foreach (var id in ids) apps.Add(await s.Apply(s.RecruiterEast, vacancy, id, sendLetter: false));

        var noReason = await Bulk(s.RecruiterEast, new
        {
            action = "move_stage", selection = new { ids }, @params = new { vacancyId = vacancy, stage = "rejected" }
        });
        noReason.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var rejected = await Bulk(s.RecruiterEast, new
        {
            action = "move_stage", selection = new { ids = new[] { ids[0] } },
            @params = new { vacancyId = vacancy, stage = "rejected", rejectReason = "Не підходить за досвідом", sendLetter = false }
        });
        (await Json(rejected))["succeeded"]!.GetValue<int>().ShouldBe(1);

        // Другий запуск: найм першого вже закритий.
        var again = await Json(await Bulk(s.RecruiterEast, new
        {
            action = "move_stage", selection = new { ids }, @params = new { vacancyId = vacancy, stage = "screening", sendLetter = false }
        }));
        Item(again, ids[0])["ok"]!.GetValue<bool>().ShouldBeFalse();
        Item(again, ids[0])["code"]!.GetValue<string>().ShouldBe("application_not_active");
        Item(again, ids[1])["ok"]!.GetValue<bool>().ShouldBeTrue();
    }

    // ---- вибір за умовою, ліміт ----

    [Fact]
    public async Task A_filter_selection_needs_the_expected_total_and_a_changed_total_gives_409_and_changes_nothing()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var target = await s.OpenVacancy();
        var ids = await Candidates(s, 4);
        foreach (var id in ids) await s.Apply(s.RecruiterEast, vacancy, id, sendLetter: false);
        var filter = new { vacancyIds = new[] { vacancy } };

        var missing = await Bulk(s.RecruiterEast, new
        {
            action = "add_to_vacancy", selection = new { filter }, @params = new { vacancyId = target, sendLetter = false }
        });
        missing.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var stale = await Bulk(s.RecruiterEast, new
        {
            action = "add_to_vacancy", selection = new { filter, expectedTotal = 3 }, @params = new { vacancyId = target, sendLetter = false }
        });
        stale.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var body = await Json(stale);
        body["code"]!.GetValue<string>().ShouldBe("selection_changed");
        body["total"]!.GetValue<int>().ShouldBe(4);
        (await fx.Sql<int>($"select count(*)::int from recruit.application where vacancy_id = '{target}'")).ShouldBe(0);

        var ok = await Bulk(s.RecruiterEast, new
        {
            action = "add_to_vacancy", selection = new { filter, expectedTotal = 4, excludeIds = new[] { ids[0] } },
            @params = new { vacancyId = target, sendLetter = false }
        });
        ok.StatusCode.ShouldBe(HttpStatusCode.OK, await ok.Content.ReadAsStringAsync());
        var result = await Json(ok);
        result["total"]!.GetValue<int>().ShouldBe(3);
        result["succeeded"]!.GetValue<int>().ShouldBe(3);
        (await fx.Sql<int>($"select count(*)::int from recruit.application where vacancy_id = '{target}'")).ShouldBe(3);
        var kind = await fx.Sql<string>($"select selection_kind from recruit.bulk_operation where id = '{result["operationId"]!.GetValue<Guid>()}'");
        kind.ShouldBe("filter");
    }

    [Fact]
    public async Task A_selection_over_the_cap_gives_422_and_creates_no_operation()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var ids = await Candidates(s, 4);
        var before = await fx.Sql<int>("select count(*)::int from recruit.bulk_operation");
        await fx.Exec("update settings.setting set value = '3' where key = 'recruiting.bulk-max'");

        var response = await Bulk(s.RecruiterEast, new
        {
            action = "add_to_vacancy", selection = new { ids }, @params = new { vacancyId = vacancy, sendLetter = false }
        });

        response.StatusCode.ShouldBe((HttpStatusCode)422);
        var body = await Json(response);
        body["code"]!.GetValue<string>().ShouldBe("bulk_too_large");
        body["total"]!.GetValue<int>().ShouldBe(4);
        (await fx.Sql<int>("select count(*)::int from recruit.bulk_operation")).ShouldBe(before);
        (await fx.Sql<int>($"select count(*)::int from recruit.application where vacancy_id = '{vacancy}'")).ShouldBe(0);
    }

    [Fact]
    public async Task Exclusions_are_subtracted_before_the_cap_and_the_expected_total_is_the_full_filter_count()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var target = await s.OpenVacancy();
        var ids = await Candidates(s, 4);
        foreach (var id in ids) await s.Apply(s.RecruiterEast, vacancy, id, sendLetter: false);
        var filter = new { vacancyIds = new[] { vacancy } };
        await fx.Exec("update settings.setting set value = '3' where key = 'recruiting.bulk-max'");

        var tooMany = await Bulk(s.RecruiterEast, new
        {
            action = "add_to_vacancy", selection = new { filter, expectedTotal = 4 }, @params = new { vacancyId = target, sendLetter = false }
        });
        tooMany.StatusCode.ShouldBe((HttpStatusCode)422);
        (await Json(tooMany))["total"]!.GetValue<int>().ShouldBe(4);

        // Виключення чужого для вибірки id нічого не віднімає: ліміт рахується в SQL за фактичним складом.
        var foreignExclusion = await Bulk(s.RecruiterEast, new
        {
            action = "add_to_vacancy", selection = new { filter, expectedTotal = 4, excludeIds = new[] { Guid.NewGuid() } },
            @params = new { vacancyId = target, sendLetter = false }
        });
        foreignExclusion.StatusCode.ShouldBe((HttpStatusCode)422);

        var ok = await Bulk(s.RecruiterEast, new
        {
            action = "add_to_vacancy", selection = new { filter, expectedTotal = 4, excludeIds = new[] { ids[3] } },
            @params = new { vacancyId = target, sendLetter = false }
        });
        ok.StatusCode.ShouldBe(HttpStatusCode.OK, await ok.Content.ReadAsStringAsync());
        (await Json(ok))["succeeded"]!.GetValue<int>().ShouldBe(3);
        (await fx.Sql<int>($"select count(*)::int from recruit.application where vacancy_id = '{target}' and candidate_id = '{ids[3]}'")).ShouldBe(0);
    }

    [Fact]
    public async Task The_cap_setting_is_clamped_to_500_and_a_full_result_is_stored_for_the_repeat()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        await fx.Exec("update settings.setting set value = '100000' where key = 'recruiting.bulk-max'");
        var body501 = new
        {
            action = "add_to_vacancy", selection = new { ids = Enumerable.Range(0, 501).Select(_ => Guid.NewGuid()).ToArray() },
            @params = new { vacancyId = vacancy, sendLetter = false }
        };
        var over = await Bulk(s.RecruiterEast, body501);
        over.StatusCode.ShouldBe((HttpStatusCode)422);
        (await Json(over))["total"]!.GetValue<int>().ShouldBe(501);

        // 500 рядків з помилкою — найбільша відповідь: вона вміщується в ліміт збереженої відповіді, і повтор віддає її.
        var body500 = new
        {
            action = "add_to_vacancy", selection = new { ids = Enumerable.Range(0, 500).Select(_ => Guid.NewGuid()).ToArray() },
            @params = new { vacancyId = vacancy, sendLetter = false }
        };
        var key = NewKey();
        var first = await Bulk(s.RecruiterEast, body500, key);
        first.StatusCode.ShouldBe(HttpStatusCode.OK, await first.Content.ReadAsStringAsync());
        (await Json(first))["failed"]!.GetValue<int>().ShouldBe(500);
        var second = await Bulk(s.RecruiterEast, body500, key);
        second.StatusCode.ShouldBe(HttpStatusCode.OK);
        second.Headers.GetValues("Idempotency-Replayed").Single().ShouldBe("true");
        (await second.Content.ReadAsStringAsync()).ShouldBe(await first.Content.ReadAsStringAsync());
    }

    // ---- доступ, ідемпотентність ----

    [Fact]
    public async Task The_idempotency_key_is_required_and_a_repeat_replays_the_first_result()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var ids = await Candidates(s, 2);
        var body = new { action = "add_to_vacancy", selection = new { ids }, @params = new { vacancyId = vacancy, sendLetter = false } };

        (await Bulk(s.RecruiterEast, body, key: string.Empty)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var key = NewKey();
        var first = await Bulk(s.RecruiterEast, body, key);
        var second = await Bulk(s.RecruiterEast, body, key);

        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        second.StatusCode.ShouldBe(HttpStatusCode.OK);
        second.Headers.GetValues("Idempotency-Replayed").Single().ShouldBe("true");
        (await Json(second))["operationId"]!.GetValue<Guid>().ShouldBe((await Json(first))["operationId"]!.GetValue<Guid>());
        (await fx.Sql<int>($"select count(*)::int from recruit.application where vacancy_id = '{vacancy}'")).ShouldBe(2);
    }

    [Fact]
    public async Task Without_the_permission_or_with_the_toggle_off_nothing_is_processed()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var ids = await Candidates(s, 1);
        var body = new { action = "add_to_vacancy", selection = new { ids }, @params = new { vacancyId = vacancy, sendLetter = false } };
        var before = await fx.Sql<int>("select count(*)::int from recruit.bulk_operation");

        (await Bulk(s.Manager, body)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'recruiting.bulk'");
        (await Bulk(s.RecruiterEast, body)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        (await fx.Sql<int>("select count(*)::int from recruit.bulk_operation")).ShouldBe(before);
        (await fx.Sql<int>($"select count(*)::int from recruit.application where vacancy_id = '{vacancy}'")).ShouldBe(0);
    }

    [Fact]
    public async Task The_operation_is_visible_to_its_author_and_a_foreign_one_looks_like_a_missing_one()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var ids = await Candidates(s, 1);
        var result = await Json(await Bulk(s.RecruiterEast, new
        {
            action = "add_to_vacancy", selection = new { ids }, @params = new { vacancyId = vacancy, sendLetter = false }
        }));
        var id = result["operationId"]!.GetValue<Guid>();

        (await s.RecruiterEast.Get($"{Api}/bulk-operations/{id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        var foreign = await s.RecruiterWest.Get($"{Api}/bulk-operations/{id}");
        var random = await s.RecruiterWest.Get($"{Api}/bulk-operations/{Guid.NewGuid()}");
        foreign.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        random.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Json(foreign))["code"]!.GetValue<string>().ShouldBe((await Json(random))["code"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_operation_log_keeps_neither_the_search_text_nor_the_reject_reason()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var ids = await Candidates(s, 1);
        await s.Apply(s.RecruiterEast, vacancy, ids[0], sendLetter: false);
        const string reason = "Секретна-причина-відмови";

        var response = await Bulk(s.RecruiterEast, new
        {
            action = "move_stage", selection = new { q = $"Масовий{s.Tag}", filter = new { vacancyIds = new[] { vacancy } }, expectedTotal = 1 },
            @params = new { vacancyId = vacancy, stage = "rejected", rejectReason = reason, sendLetter = false }
        });

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var id = (await Json(response))["operationId"]!.GetValue<Guid>();
        var row = await fx.Sql<string>($"select row_to_json(o)::text from recruit.bulk_operation o where id = '{id}'");
        row.ShouldNotContain(s.Tag);
        row.ShouldNotContain(reason);
        (await fx.Sql<bool>($"select has_query from recruit.bulk_operation where id = '{id}'")).ShouldBeTrue();
        (await Json(await s.RecruiterEast.Get($"{Api}/bulk-operations/{id}")))["hasQuery"]!.GetValue<bool>().ShouldBeTrue();
    }

    // ---- резерв ----

    [Fact]
    public async Task Reserve_needs_an_explicit_mode()
    {
        var s = await Slice1Scenario.Create(fx);
        var ids = await Candidates(s, 1);

        foreach (var parameters in new object?[] { null, new { }, new { reserveMode = "close" } })
        {
            var response = await Bulk(s.RecruiterEast, new { action = "move_to_reserve", selection = new { ids }, @params = parameters });
            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }
        (await fx.Sql<bool>($"select reserve_since is null from recruit.candidate where id = '{ids[0]}'")).ShouldBeTrue();
    }

    [Fact]
    public async Task Keep_applications_puts_candidates_in_reserve_and_leaves_their_applications_active()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var ids = await Candidates(s, 2);
        var application = await s.Apply(s.RecruiterEast, vacancy, ids[0], sendLetter: false);

        var response = await Bulk(s.RecruiterEast, new
        {
            action = "move_to_reserve", selection = new { ids }, @params = new { reserveMode = "keep_applications" }
        });

        var result = await Json(response);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, result.ToJsonString());
        result["succeeded"]!.GetValue<int>().ShouldBe(2);
        foreach (var id in ids)
        {
            Item(result, id)["closedApplications"]!.GetValue<int>().ShouldBe(0);
            (await fx.Sql<bool>($"select reserve_since is not null from recruit.candidate where id = '{id}'")).ShouldBeTrue();
        }
        (await fx.Sql<string>($"select lower(status) from recruit.application where id = '{application}'")).ShouldBe("active");
        (await fx.Sql<int>($"select count(*)::int from recruit.reserve_entry where candidate_id = any(array['{ids[0]}','{ids[1]}']::uuid[])")).ShouldBe(2);
    }

    [Fact]
    public async Task Close_applications_withdraws_visible_active_applications_but_not_those_outside_the_scope()
    {
        var s = await Slice1Scenario.Create(fx);
        var eastA = await s.OpenVacancy();
        var eastB = await s.OpenVacancy();
        var west = await s.OpenVacancy(west: true);
        var ids = await Candidates(s, 2);
        var a = await s.Apply(s.RecruiterEast, eastA, ids[0], sendLetter: false);
        var b = await s.Apply(s.RecruiterEast, eastB, ids[0], sendLetter: false);
        // Найм на Західній вакансії бачить лише Захід: Схід його не закриває й не лічить.
        var hidden = await s.Apply(s.Hr, west, ids[0], sendLetter: false);

        var response = await Bulk(s.RecruiterEast, new
        {
            action = "move_to_reserve", selection = new { ids }, @params = new { reserveMode = "close_applications" }
        });

        var result = await Json(response);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, result.ToJsonString());
        Item(result, ids[0])["closedApplications"]!.GetValue<int>().ShouldBe(2);
        Item(result, ids[1])["closedApplications"]!.GetValue<int>().ShouldBe(0);
        (await fx.Sql<string>($"select lower(status) from recruit.application where id = '{a}'")).ShouldBe("withdrawn");
        (await fx.Sql<string>($"select lower(status) from recruit.application where id = '{b}'")).ShouldBe("withdrawn");
        (await fx.Sql<string>($"select lower(status) from recruit.application where id = '{hidden}'")).ShouldBe("active");
        var operationId = result["operationId"]!.GetValue<Guid>();
        (await fx.Sql<int>($"select count(*)::int from recruit.stage_transition where bulk_operation_id = '{operationId}'")).ShouldBe(2);
    }

    [Fact]
    public async Task A_candidate_already_in_reserve_is_reported_and_a_foreign_one_is_not_found()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var ids = await Candidates(s, 1);
        var foreign = await s.NewCandidate(s.RecruiterWest, $"Західний{s.Tag} Запис");
        var foreignVacancy = await s.OpenVacancy(west: true);
        await s.Apply(s.RecruiterWest, foreignVacancy, foreign, sendLetter: false);
        object Body(IEnumerable<Guid> list) => new
        {
            action = "move_to_reserve", selection = new { ids = list }, @params = new { reserveMode = "keep_applications" }
        };

        (await Bulk(s.RecruiterEast, Body(ids))).StatusCode.ShouldBe(HttpStatusCode.OK);
        var second = await Json(await Bulk(s.RecruiterEast, Body(ids.Append(foreign))));

        Item(second, ids[0])["ok"]!.GetValue<bool>().ShouldBeTrue();
        Item(second, ids[0])["code"]!.GetValue<string>().ShouldBe("already_in_reserve");
        Item(second, foreign)["code"]!.GetValue<string>().ShouldBe("not_found");
        (await fx.Sql<bool>($"select reserve_since is null from recruit.candidate where id = '{foreign}'")).ShouldBeTrue();
        _ = vacancy;
    }
}
