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
        foreach (var endpoint in endpoints)
        {
            var requirement = endpoint.Metadata.GetMetadata<RequirePermissionMetadata>();
            requirement.ShouldNotBeNull($"Ендпоінт {endpoint.RoutePattern.RawText} без RequirePermission");
            registered.ShouldContain(requirement.Permission, $"{endpoint.RoutePattern.RawText}: дозвіл не зареєстровано модулем");
        }
    }
}
