using System.Net;
using System.Text.Json.Nodes;

namespace Hrm.IntegrationTests;

/// <summary>
/// Психологія: імена клієнтів за запитом (<c>psych.names-on-demand</c>), коди клієнтів, список лише власних консультацій і fail-closed
/// журнал доступу для нотаток (TDD «API для інтерфейсу найму», PR 2). Усі дані вигадані.
/// </summary>
[Collection("hrm")]
public class PsychNamesTests(HrmFixture fx) : IAsyncLifetime
{
    private readonly PsychHarness _psych = new(fx);
    private const string B = PsychHarness.Base;
    private const string Toggle = "psych.names-on-demand";

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await fx.Exec($"update settings.feature_toggle set enabled = false where key = '{Toggle}'");
        await fx.Exec("grant select, insert on psych.access_log to hrm_psych");
    }

    private Task OnDemand(bool on) =>
        fx.Exec($"update settings.feature_toggle set enabled = {(on ? "true" : "false")} where key = '{Toggle}'");

    private static string Name(string tag) => $"Вигаданий{tag} Клієнт";

    private async Task<(PsychUser Psych, Guid Consultation, Guid Client, string Name)> Card(string? name = null)
    {
        var p = await _psych.NewPsychologist();
        var clientName = name ?? Name(Guid.NewGuid().ToString("N")[..6]);
        var card = await _psych.ManualConsultation(p, clientName, null, finalize: false);
        var view = await p.Client.Read<JsonNode>(await p.Client.Get($"{B}/consultations/{card}"));
        return (p, card, view["consultation"]!["client"]!["id"]!.GetValue<Guid>(), clientName);
    }

    private static JsonNode OwnRow(JsonNode list, Guid card) => list.AsArray().Single(i => i!["id"]!.GetValue<Guid>() == card)!;

    [Fact]
    public async Task With_the_toggle_the_list_is_own_only_names_are_hidden_and_codes_are_shown()
    {
        var mine = await Card();
        var other = await Card();
        await OnDemand(true);

        var response = await mine.Psych.Client.Get($"{B}/consultations");
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, text);
        var list = JsonNode.Parse(text)!;
        var row = OwnRow(list, mine.Consultation);
        row["clientName"].ShouldBeNull();
        row["clientCode"]!.GetValue<long>().ShouldBeGreaterThan(0);
        text.ShouldNotContain(mine.Name);
        list.AsArray().ShouldNotContain(i => i!["id"]!.GetValue<Guid>() == other.Consultation);
        list.AsArray().ShouldAllBe(i => i!["isMine"]!.GetValue<bool>());

        // Лічильник кодів — послідовність: у різних клієнтів різні коди.
        var otherRow = OwnRow(JsonNode.Parse(await (await other.Psych.Client.Get($"{B}/consultations")).Content.ReadAsStringAsync())!, other.Consultation);
        otherRow["clientCode"]!.GetValue<long>().ShouldNotBe(row["clientCode"]!.GetValue<long>());
    }

    [Fact]
    public async Task With_the_toggle_the_lead_lists_all_consultations_without_names()
    {
        var mine = await Card();
        var lead = await _psych.Lead();
        await OnDemand(true);

        var response = await lead.Get($"{B}/consultations?staffId={mine.Psych.StaffId}");
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, text);
        var row = OwnRow(JsonNode.Parse(text)!, mine.Consultation);
        row["isMine"]!.GetValue<bool>().ShouldBeFalse();
        row["clientName"].ShouldBeNull();
        row["clientCode"]!.GetValue<long>().ShouldBeGreaterThan(0);
        text.ShouldNotContain(mine.Name);
    }

    [Fact]
    public async Task List_schedule_and_history_return_no_names_when_the_access_log_write_fails()
    {
        var p = await _psych.NewPsychologist();
        var (employee, e) = await _psych.NewEmployee();
        var booking = await _psych.BookOk(e, await _psych.Slot(p, 220));
        var card = await _psych.OpenConsultation(p, booking);
        var client = (await p.Client.Read<JsonNode>(await p.Client.Get($"{B}/consultations/{card}")))["consultation"]!["client"]!["id"]!.GetValue<Guid>();
        var from = DateTimeOffset.UtcNow.AddDays(-1).ToString("O");
        var to = DateTimeOffset.UtcNow.AddDays(30).ToString("O");
        await OnDemand(false);

        await fx.Exec("revoke insert on psych.access_log from hrm_psych");
        try
        {
            foreach (var url in new[]
                     {
                         $"{B}/consultations", $"{B}/schedule?from={Uri.EscapeDataString(from)}&to={Uri.EscapeDataString(to)}",
                         $"{B}/clients/{client}/history"
                     })
            {
                var response = await p.Client.Get(url);
                var text = await response.Content.ReadAsStringAsync();
                response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable, $"{url}: {text}");
                (await response.Code()).ShouldBe("access_log_unavailable");
                text.ShouldNotContain(employee.Name);
            }
        }
        finally { await fx.Exec("grant select, insert on psych.access_log to hrm_psych"); }

        // Після відновлення журналу ті самі запити віддають дані (без тогла — з іменем).
        (await p.Client.Get($"{B}/consultations")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await p.Client.Get($"{B}/clients/{client}/history")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Without_the_toggle_everything_works_as_before()
    {
        var mine = await Card();
        var other = await Card();
        await OnDemand(false);

        var list = JsonNode.Parse(await (await mine.Psych.Client.Get($"{B}/consultations?staffId={other.Psych.StaffId}")).Content.ReadAsStringAsync())!;
        OwnRow(list, other.Consultation)["clientName"]!.GetValue<string>().ShouldBe(other.Name);
        var card = await mine.Psych.Client.Read<JsonNode>(await mine.Psych.Client.Get($"{B}/consultations/{other.Consultation}"));
        card["consultation"]!["client"]!["fullName"]!.GetValue<string>().ShouldBe(other.Name);
        (await mine.Psych.Client.Post($"{B}/clients/{other.Client}/name/read")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task With_the_toggle_the_card_and_history_hide_the_name_and_a_foreign_card_is_not_found_except_for_the_lead()
    {
        var mine = await Card();
        var colleague = await _psych.NewPsychologist();
        var lead = await _psych.Lead();
        await OnDemand(true);

        var own = await mine.Psych.Client.Read<JsonNode>(await mine.Psych.Client.Get($"{B}/consultations/{mine.Consultation}"));
        var client = own["consultation"]!["client"]!;
        client["fullName"].ShouldBeNull();
        client["department"].ShouldBeNull();
        client["position"].ShouldBeNull();
        client["code"]!.GetValue<long>().ShouldBeGreaterThan(0);

        var history = await mine.Psych.Client.Get($"{B}/clients/{mine.Client}/history");
        var historyText = await history.Content.ReadAsStringAsync();
        history.StatusCode.ShouldBe(HttpStatusCode.OK, historyText);
        historyText.ShouldNotContain(mine.Name);

        (await colleague.Client.Get($"{B}/consultations/{mine.Consultation}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await colleague.Client.Get($"{B}/clients/{mine.Client}/history")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var leadView = await lead.Get($"{B}/consultations/{mine.Consultation}");
        leadView.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await leadView.Content.ReadAsStringAsync()).ShouldNotContain(mine.Name);
    }

    [Fact]
    public async Task With_the_toggle_the_schedule_shows_client_codes_only_and_a_foreign_schedule_is_not_found()
    {
        var p = await _psych.NewPsychologist();
        var colleague = await _psych.NewPsychologist();
        var (employee, e) = await _psych.NewEmployee();
        var booking = await _psych.BookOk(e, await _psych.Slot(p, 200));
        var from = DateTimeOffset.UtcNow.ToString("O");
        var to = DateTimeOffset.UtcNow.AddDays(30).ToString("O");
        string Url(Guid? staff = null) => $"{B}/schedule?from={Uri.EscapeDataString(from)}&to={Uri.EscapeDataString(to)}" + (staff is { } s ? $"&staffId={s}" : "");

        await OnDemand(false);
        var plain = await p.Client.Read<JsonNode>(await p.Client.Get(Url()));
        plain["items"]!.AsArray().Select(i => i!["booking"]).First(b => b is not null && b["id"]!.GetValue<Guid>() == booking)!["clientName"]!
            .GetValue<string>().ShouldBe(employee.Name);

        await OnDemand(true);
        var hiddenResponse = await p.Client.Get(Url());
        var hiddenText = await hiddenResponse.Content.ReadAsStringAsync();
        hiddenResponse.StatusCode.ShouldBe(HttpStatusCode.OK, hiddenText);
        hiddenText.ShouldNotContain(employee.Name);
        var shown = JsonNode.Parse(hiddenText)!["items"]!.AsArray().Select(i => i!["booking"]).First(b => b is not null && b["id"]!.GetValue<Guid>() == booking)!;
        shown["clientName"].ShouldBeNull();
        shown["clientCode"]!.GetValue<long>().ShouldBeGreaterThan(0);

        (await colleague.Client.Get(Url(p.StaffId))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await (await _psych.Lead()).Get(Url(p.StaffId))).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task The_name_is_read_by_a_separate_request_after_an_access_log_row_and_only_by_a_related_psychologist_or_the_lead()
    {
        var mine = await Card();
        var unrelated = await _psych.NewPsychologist();
        var lead = await _psych.Lead();
        await OnDemand(true);

        var read = await mine.Psych.Client.Post($"{B}/clients/{mine.Client}/name/read");
        var body = await mine.Psych.Client.Read<JsonNode>(read);
        body["fullName"]!.GetValue<string>().ShouldBe(mine.Name);
        (await fx.Sql<int>($"select count(*)::int from psych.access_log where action = 'view_name' and '{mine.Client}' = any(entity_ids) and user_id = '{mine.Psych.User.Id}'"))
            .ShouldBe(1);
        read.Headers.CacheControl?.NoStore.ShouldBe(true);

        // Чужий і неіснуючий клієнт неможливо розрізнити.
        var foreign = await unrelated.Client.Post($"{B}/clients/{mine.Client}/name/read");
        var random = await unrelated.Client.Post($"{B}/clients/{Guid.NewGuid()}/name/read");
        foreign.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        random.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await foreign.Code()).ShouldBe(await random.Code());
        (await fx.Sql<int>($"select count(*)::int from psych.access_log where action = 'view_name' and user_id = '{unrelated.User.Id}'")).ShouldBe(0);

        (await lead.Post($"{B}/clients/{mine.Client}/name/read")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await fx.Sql<int>($"select count(*)::int from psych.access_log where action = 'view_name' and '{mine.Client}' = any(entity_ids) and staff_kind = 'lead'")).ShouldBe(1);
    }

    [Fact]
    public async Task The_name_is_not_returned_when_the_access_log_write_fails()
    {
        var mine = await Card();
        await OnDemand(true);
        await fx.Exec("revoke insert on psych.access_log from hrm_psych");
        try
        {
            var response = await mine.Psych.Client.Post($"{B}/clients/{mine.Client}/name/read");
            var text = await response.Content.ReadAsStringAsync();
            response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable, text);
            (await response.Code()).ShouldBe("access_log_unavailable");
            text.ShouldNotContain(mine.Name);
        }
        finally { await fx.Exec("grant select, insert on psych.access_log to hrm_psych"); }
        (await fx.Sql<int>($"select count(*)::int from psych.access_log where action = 'view_name' and '{mine.Client}' = any(entity_ids)")).ShouldBe(0);
    }

    [Fact]
    public async Task Notes_are_not_returned_when_the_access_log_write_fails_and_are_after_it_recovers()
    {
        var p = await _psych.NewPsychologist();
        var (_, e) = await _psych.NewEmployee();
        var booking = await _psych.BookOk(e, await _psych.Slot(p, 210));
        var card = await _psych.OpenConsultation(p, booking);
        (await p.Client.Put($"{B}/consultations/{card}/notes", new { notes = PsychHarness.NotesText })).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        string Rows() => $"select count(*)::int from psych.access_log where action = 'view_notes' and '{card}' = any(entity_ids)";
        var before = await fx.Sql<int>(Rows());

        await fx.Exec("revoke insert on psych.access_log from hrm_psych");
        try
        {
            var response = await p.Client.Post($"{B}/consultations/{card}/notes/read", new { });
            var text = await response.Content.ReadAsStringAsync();
            response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable, text);
            (await response.Code()).ShouldBe("access_log_unavailable");
            text.ShouldNotContain(PsychHarness.NotesText);
            // Картка консультації теж не віддається без запису в журнал.
            var view = await p.Client.Get($"{B}/consultations/{card}");
            view.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        }
        finally { await fx.Exec("grant select, insert on psych.access_log to hrm_psych"); }
        (await fx.Sql<int>(Rows())).ShouldBe(before);

        var ok = await p.Client.Read<JsonNode>(await p.Client.Post($"{B}/consultations/{card}/notes/read", new { }));
        ok["notes"]!.GetValue<string>().ShouldBe(PsychHarness.NotesText);
        (await fx.Sql<int>(Rows())).ShouldBe(before + 1);
    }
}
