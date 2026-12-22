using System.Text.Json.Nodes;

namespace Hrm.IntegrationTests;

/// <summary>Пошук справ прийому й звільнення за ПІБ (<c>q</c>): частина прізвища, без урахування регістру, у межах області, спецсимволи — літери.</summary>
public partial class OnboardingTests
{
    private static async Task<List<Guid>> FindCases(ApiClient client, string api, string q) =>
        (await client.GetJson($"{api}/cases?limit=100&q={Uri.EscapeDataString(q)}"))["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()).ToList();

    [Fact]
    public async Task Exit_cases_are_found_by_part_of_the_name_only_inside_the_scope()
    {
        await using var w = await NewExitWorld();
        var a = await NewExitLeaver(w);
        var b = await NewExitLeaver(w);
        var first = (await CreateExit(w, a))["id"]!.GetValue<Guid>();
        await CreateExit(w, b);
        var stranger = fx.ClientFor(await fx.CreateUser("hiring_manager", Hrm.Platform.Security.ScopeKind.Subtree, w.Other.Id));

        (await FindCases(w.Hr, ExitApi, $"  {a.Person.LastName.ToUpperInvariant()} ")).ShouldBe([first]);
        (await FindCases(w.Manager, ExitApi, a.Person.LastName)).ShouldBe([first]);
        (await FindCases(stranger, ExitApi, a.Person.LastName)).ShouldBeEmpty();
        // «%» і «_» — звичайні літери, а не «будь-що».
        (await FindCases(w.Hr, ExitApi, "%")).ShouldBeEmpty();
        (await FindCases(w.Hr, ExitApi, a.Person.LastName[..^1] + "_")).ShouldBeEmpty();
    }

    [Fact]
    public async Task Onboarding_cases_are_found_by_part_of_the_name()
    {
        var h = await Hire();
        var other = await Hire(h.S);
        var name = (await h.S.Hr.GetJson($"{Api}/cases/{h.Case}"))["newcomerName"]!.GetValue<string>();

        var found = await FindCases(h.S.Hr, Api, name.ToLowerInvariant());

        found.ShouldContain(h.Case);
        found.ShouldNotContain(other.Case);
        (await FindCases(h.S.Hr, Api, "%")).ShouldBeEmpty();
    }
}
