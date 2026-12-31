using Hrm.Platform.Domain;
using Hrm.Platform.Security;
using Hrm.Platform.Web;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Shouldly;

namespace Hrm.ArchitectureTests;

/// <summary>Кадрові події (TDD hr-events-orders, ADR-0025): дозвіл і тогл на кожному ендпоінті, події лише з id і кодами, примітки — [Sensitive].</summary>
public class HrEventRules
{
    [Fact]
    public void Every_hr_events_endpoint_has_a_hr_event_permission_and_the_hr_events_feature()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => TestKeys.Apply(b));
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is { } t && t.StartsWith("/api/v1/hr-events", StringComparison.Ordinal)).ToList();
        endpoints.Count.ShouldBeGreaterThanOrEqualTo(15);
        foreach (var endpoint in endpoints)
        {
            var path = endpoint.RoutePattern.RawText!;
            endpoint.Metadata.GetMetadata<RequirePermissionMetadata>().ShouldNotBeNull(path).Permission.ShouldStartWith("hradmin.hr-event.", Case.Sensitive, path);
            endpoint.Metadata.GetMetadata<RequireFeatureMetadata>().ShouldNotBeNull(path).Key.ShouldBe("hr-events", path);
        }
    }

    [Fact]
    public void Hr_event_integration_events_carry_only_ids_codes_and_dates()
    {
        var contracts = Modules.All.Single(m => m.Name == "HrAdmin").Contracts;
        var codes = new HashSet<string> { "Kind", "Step", "SourceRef", "Code", "Status" };
        var events = contracts.GetExportedTypes().Where(t => t.Name.StartsWith("HrEvent", StringComparison.Ordinal) && typeof(Hrm.Platform.Messaging.IIntegrationEvent).IsAssignableFrom(t)).ToList();
        events.Select(t => t.Name).Order().ShouldBe(["HrEventAccessChangeOpened", "HrEventClosed", "HrEventMismatch", "HrEventOpened", "HrEventOrderRegistered", "HrEventOrderSigned", "HrEventPurged", "HrEventStepOverdue"]);
        foreach (var type in events)
            type.GetProperties().Where(p => p.PropertyType == typeof(string) && !codes.Contains(p.Name)).Select(p => $"{type.Name}.{p.Name}").ShouldBeEmpty();
    }

    /// <summary>
    /// Порти 1С і DocNet — внутрішні для HR Admin (ADR-0025): інші модулі наказів не пишуть. Інтерфейси не публічні й не з'являються в жодній
    /// Contracts-збірці; адаптери теж внутрішні.
    /// </summary>
    [Fact]
    public void Hr_event_ports_are_internal_to_hr_admin()
    {
        string[] ports = ["IOneCWriter", "IDocNetGateway"];
        foreach (var module in Modules.All)
            module.Contracts.GetTypes().Select(t => t.Name).Where(ports.Contains).ShouldBeEmpty($"{module.Name}.Contracts");
        var hrAdmin = Modules.All.Single(m => m.Name == "HrAdmin").Implementation.GetTypes();
        foreach (var port in ports)
        {
            var type = hrAdmin.Single(t => t.Name == port);
            type.IsInterface.ShouldBeTrue(port);
            type.IsPublic.ShouldBeFalse($"{port} має бути internal");
            foreach (var adapter in hrAdmin.Where(t => t is { IsClass: true, IsAbstract: false } && type.IsAssignableFrom(t)))
                adapter.IsPublic.ShouldBeFalse($"{adapter.Name} має бути internal");
        }
        // Інші модулі не мають власних «записувачів» у 1С чи DocNet з тими самими іменами.
        foreach (var module in Modules.All.Where(m => m.Name != "HrAdmin"))
            module.Implementation.GetTypes().Select(t => t.Name).Where(ports.Contains).ShouldBeEmpty(module.Name);
    }

    [Fact]
    public void Hr_event_notes_and_reasons_are_sensitive()
    {
        var sensitive = typeof(SensitiveAttribute);
        var domain = Modules.All.Single(m => m.Name == "HrAdmin").Implementation.GetTypes().Where(t => t.Namespace == "Hrm.Modules.HrAdmin.Domain" && t.IsClass).ToList();
        foreach (var (type, property) in new[] { ("HrEvent", "Note"), ("HrEvent", "CancelReason"), ("HrEventStep", "Note"), ("HrEventStep", "SkipReason") })
            domain.Single(t => t.Name == type).GetProperty(property)!.GetCustomAttributes(sensitive, false).ShouldNotBeEmpty($"{type}.{property} має бути [Sensitive]");
    }
}
