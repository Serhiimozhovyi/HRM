using Hrm.Platform.Security;
using Hrm.Platform.Web;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Shouldly;

namespace Hrm.ArchitectureTests;

public class FeatureAndPermissionRules
{
    [Fact]
    public void Every_feature_definition_has_ticket_title_and_purpose()
    {
        var features = ModuleCatalog.All.SelectMany(m => m.Features).ToList();

        features.Count.ShouldBeGreaterThanOrEqualTo(4);
        foreach (var f in features)
        {
            f.Key.ShouldNotBeNullOrWhiteSpace();
            f.Ticket.ShouldNotBeNullOrWhiteSpace($"{f.Key}: немає тикета");
            f.Title.ShouldNotBeNullOrWhiteSpace($"{f.Key}: немає назви");
            f.Purpose.ShouldNotBeNullOrWhiteSpace($"{f.Key}: немає призначення");
        }
        features.Select(f => f.Key).ShouldBeUnique();
    }

    [Fact]
    public void Permission_codes_are_unique_and_described()
    {
        var permissions = ModuleCatalog.All.SelectMany(m => m.Permissions).ToList();

        permissions.Select(p => p.Code).ShouldBeUnique();
        permissions.ShouldAllBe(p => !string.IsNullOrWhiteSpace(p.Description));
    }

    [Fact]
    public void Every_api_endpoint_requires_a_registered_permission()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => TestKeys.Apply(b));
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/api", StringComparison.OrdinalIgnoreCase) == true)
            .ToList();
        var registered = ModuleCatalog.All.SelectMany(m => m.Permissions).Select(p => p.Code).ToHashSet();

        endpoints.Count.ShouldBeGreaterThan(10);
        var authenticatedOnly = new List<string>();
        foreach (var endpoint in endpoints)
        {
            // Вхідні дії кабінету — єдиний виняток: лише автентифікація, а кожне джерело саме перевіряє дозволи й область.
            if (endpoint.Metadata.GetMetadata<AuthenticatedOnlyMetadata>() is not null)
            {
                endpoint.Metadata.GetOrderedMetadata<Microsoft.AspNetCore.Authorization.IAuthorizeData>()
                    .ShouldNotBeEmpty($"{endpoint.RoutePattern.RawText}: ендпоінт без авторизації");
                authenticatedOnly.Add(endpoint.RoutePattern.RawText!);
                continue;
            }
            var requirement = endpoint.Metadata.GetMetadata<RequirePermissionMetadata>();
            requirement.ShouldNotBeNull($"Ендпоінт {endpoint.RoutePattern.RawText} без RequirePermission");
            registered.ShouldContain(requirement.Permission, $"{endpoint.RoutePattern.RawText}: дозвіл не зареєстровано модулем");
        }
    }

    [Fact]
    public void Only_the_manager_inbox_is_authenticated_only()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => TestKeys.Apply(b));
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<AuthenticatedOnlyMetadata>() is not null).Select(e => e.RoutePattern.RawText).ToList();
        endpoints.ShouldBe(["/api/v1/manager/inbox"]);
    }

    [Fact]
    public void Manager_list_endpoints_accept_a_department_scope_and_are_behind_the_toggle()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => TestKeys.Apply(b));
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/api/v1/manager/", StringComparison.Ordinal) == true).ToList();
        endpoints.Select(e => e.RoutePattern.RawText!).Order().ToList().ShouldBe(
            ["/api/v1/manager/absences", "/api/v1/manager/deadlines", "/api/v1/manager/inbox", "/api/v1/manager/newcomers", "/api/v1/manager/people", "/api/v1/manager/risks", "/api/v1/manager/scope",
             "/api/v1/manager/staffing", "/api/v1/manager/summary", "/api/v1/manager/team", "/api/v1/manager/team/{personId:guid}", "/api/v1/manager/vacancies"]);
        foreach (var endpoint in endpoints)
        {
            endpoint.Metadata.GetMetadata<RequireFeatureMetadata>().ShouldNotBeNull($"{endpoint.RoutePattern.RawText}: немає тоглу manager-cabinet");
            var path = endpoint.RoutePattern.RawText!;
            // Картка працівника — не список: область перевіряє обробник (чужа людина — 404, ManagerAbsencesTests).
            if (path.EndsWith("/scope", StringComparison.Ordinal) || path.EndsWith("/inbox", StringComparison.Ordinal) || path.EndsWith("/{personId:guid}", StringComparison.Ordinal)) continue;
            var parameters = endpoint.Metadata.GetMetadata<System.Reflection.MethodInfo>()!.GetParameters().Select(p => p.Name).ToList();
            parameters.ShouldContain("departmentId", $"{path}: list-ендпоінт без параметра підрозділу (області)");
        }
        // Секції з правом-джерелом перевіряють і дозвіл кабінету, і дозвіл джерела.
        foreach (var (path, source) in new[]
                 {
                     ("/api/v1/manager/vacancies", "recruiting.vacancy.read"), ("/api/v1/manager/newcomers", "onboarding.case.read"),
                     ("/api/v1/manager/absences", "manager.absence.read"), ("/api/v1/manager/deadlines", "manager.team.read")
                 })
        {
            var filters = endpoints.Single(e => e.RoutePattern.RawText == path).Metadata.GetOrderedMetadata<RequirePermissionMetadata>().Select(m => m.Permission).ToList();
            filters.ShouldBe(["manager.cabinet.read", source]);
        }
    }

    [Fact]
    public void An_exit_case_from_an_onboarding_case_needs_the_hr_permissions_of_both_processes()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => TestKeys.Apply(b));
        factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Single(e => e.RoutePattern.RawText == "/api/v1/offboarding/cases/from-onboarding/{onboardingCaseId:guid}")
            .Metadata.GetOrderedMetadata<RequirePermissionMetadata>().Select(m => m.Permission).ToList()
            .ShouldBe(["offboarding.case.manage", "onboarding.case.manage"]);
    }

    [Fact]
    public void Absence_import_is_behind_its_toggle_and_the_import_permission()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => TestKeys.Apply(b));
        var endpoint = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Single(e => e.RoutePattern.RawText == "/api/v1/org/absences/import");
        endpoint.Metadata.GetMetadata<RequireFeatureMetadata>()!.Key.ShouldBe("org.absence-import");
        endpoint.Metadata.GetMetadata<RequirePermissionMetadata>()!.Permission.ShouldBe("org.import");
        // Секції зрізу 2 вимагають і тогл кабінету, і власний тогл відсутностей.
        foreach (var path in new[] { "/api/v1/manager/absences", "/api/v1/manager/deadlines" })
        {
            var keys = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
                .Single(e => e.RoutePattern.RawText == path).Metadata.GetOrderedMetadata<RequireFeatureMetadata>().Select(m => m.Key).ToList();
            keys.ShouldBe(["manager-cabinet", "manager-cabinet.absences"]);
        }
    }

    [Fact]
    public void Agent_endpoints_require_agent_authentication_and_never_cookie_auth()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => TestKeys.Apply(b));
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is { } t && (t.StartsWith("/agent/", StringComparison.OrdinalIgnoreCase)
                || t.StartsWith("/mcp", StringComparison.OrdinalIgnoreCase)))
            .ToList();

        endpoints.Count.ShouldBeGreaterThanOrEqualTo(6);
        foreach (var endpoint in endpoints)
        {
            var authorize = endpoint.Metadata.GetOrderedMetadata<Microsoft.AspNetCore.Authorization.IAuthorizeData>();
            authorize.ShouldNotBeEmpty($"{endpoint.RoutePattern.RawText}: ендпоінт агента без авторизації");
            authorize.ShouldAllBe(a => a.Policy != null && a.Policy.StartsWith("Agent", StringComparison.Ordinal),
                $"{endpoint.RoutePattern.RawText}: політика не агентська");
            endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.IAllowAnonymous>()
                .ShouldBeNull($"{endpoint.RoutePattern.RawText}: анонімний доступ");
        }
    }
}
