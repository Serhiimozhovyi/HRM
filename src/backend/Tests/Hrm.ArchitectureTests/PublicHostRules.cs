extern alias publichost;
using System.Reflection;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Shouldly;
using PublicHost = publichost::Hrm.Public.PublicHost;

namespace Hrm.ArchitectureTests;

/// <summary>Hrm.Public — єдиний хост в інтернеті (SDR-0001, п. 7): мінімальна поверхня й мінімальний набір збірок.</summary>
public class PublicHostRules
{
    private static readonly string[] AllowedImplementations =
        ["Hrm.Platform", "Hrm.Platform.Hosting", "Hrm.Modules.CandidatePortal", "Hrm.Modules.Files", "Hrm.Modules.Settings"];

    [Fact]
    public void Public_host_references_only_candidate_portal_files_settings_and_platform_implementations()
    {
        var seen = new HashSet<string>();
        var queue = new Queue<Assembly>([typeof(PublicHost).Assembly]);
        while (queue.Count > 0)
        {
            var assembly = queue.Dequeue();
            foreach (var reference in assembly.GetReferencedAssemblies().Where(a => a.Name!.StartsWith("Hrm.", StringComparison.Ordinal)))
                if (seen.Add(reference.Name!)) queue.Enqueue(Assembly.Load(reference));
        }

        var implementations = seen.Where(n => !n.EndsWith(".Contracts", StringComparison.Ordinal)).ToList();
        implementations.Except(AllowedImplementations).ShouldBeEmpty(
            "Hrm.Public тягне реалізацію модуля, якої йому не потрібно (Recruiting, Org, Access, Notifications, Audit…)");
        // Модулі рекрутингу й оргструктури бачимо лише через Contracts.
        seen.ShouldNotContain("Hrm.Modules.Recruiting");
        seen.ShouldNotContain("Hrm.Modules.Org");
        seen.ShouldNotContain("Hrm.Platform.Web");
    }

    [Fact]
    public void Public_host_exposes_only_questionnaire_health_and_openapi_endpoints_without_staff_permissions()
    {
        using var factory = new WebApplicationFactory<publichost::Program>().WithWebHostBuilder(b => TestKeys.Apply(b));
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();

        endpoints.Count.ShouldBeGreaterThan(5);
        foreach (var endpoint in endpoints)
        {
            var pattern = endpoint.RoutePattern.RawText ?? "";
            var allowed = pattern.StartsWith("/public/v1/questionnaire", StringComparison.Ordinal)
                || pattern.StartsWith("/health", StringComparison.Ordinal)
                || pattern.StartsWith("/openapi", StringComparison.Ordinal)
                || pattern.Contains("{*", StringComparison.Ordinal); // SPA-фолбек кандидатського застосунку
            allowed.ShouldBeTrue($"Hrm.Public відкриває зайвий ендпоінт {pattern}");
            endpoint.Metadata.GetMetadata<RequirePermissionMetadata>().ShouldBeNull($"{pattern}: дозволи працівників тут не діють");
        }
    }

    [Fact]
    public void Public_host_is_not_registered_in_the_staff_module_catalog_endpoints()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => TestKeys.Apply(b));
        var patterns = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Select(e => e.RoutePattern.RawText ?? "").ToList();
        patterns.ShouldNotContain(p => p.StartsWith("/public", StringComparison.Ordinal),
            "Hrm.Web не має віддавати кандидатський API: він живе лише в Hrm.Public");
    }
}
