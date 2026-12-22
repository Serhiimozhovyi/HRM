using Hrm.Platform.Domain;
using Hrm.Platform.Web;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Shouldly;

namespace Hrm.ArchitectureTests;

/// <summary>
/// Правила зрізу «кадрові строки, військовий облік і нічна перевірка даних» (TDD hr-deadlines-military, ADR-0017): військових даних немає в
/// контрактах, поля шифруються й маскуються в журналі, кожен ендпоінт має дозвіл і тогол, граф залежностей не росте.
/// </summary>
public class HrControlRules
{
    private static readonly string[] ForbiddenWords = ["military", "reserv", "mobiliz", "tcc", "conscript"];

    [Fact]
    public void Org_and_hr_admin_contracts_carry_no_military_data()
    {
        foreach (var name in new[] { "Org", "HrAdmin" })
        {
            var contracts = Modules.All.Single(m => m.Name == name).Contracts;
            foreach (var type in contracts.GetExportedTypes())
            {
                // Статичні класи — переліки кодів (ключі тоглів, дозволи, види): це імена, а не дані. Службовий порт джоб має «RunMilitarySync».
                if ((type.IsAbstract && type.IsSealed) || type.Name == "IHrControlJobs" || type.Name == "HrMilitaryEvent") continue;
                // Агрегати для Reports (TDD hr-metrics-payroll, ADR-0017): лише лічильники підприємства — перевіряє Military_aggregates_carry_only_enterprise_counts.
                if (type.Namespace == typeof(Hrm.Modules.HrAdmin.Contracts.Metrics.IMilitaryAggregates).Namespace) continue;
                foreach (var member in type.GetProperties().Select(p => p.Name))
                    ForbiddenWords.Where(w => member.Contains(w, StringComparison.OrdinalIgnoreCase)).ShouldBeEmpty($"{type.Name}.{member}: військові дані в контракті {name}");
            }
        }
    }

    [Fact]
    public void Military_aggregates_carry_only_enterprise_counts()
    {
        var ns = typeof(Hrm.Modules.HrAdmin.Contracts.Metrics.IMilitaryAggregates).Namespace;
        typeof(Hrm.Modules.HrAdmin.Contracts.Metrics.IMilitaryAggregates).Assembly.GetExportedTypes().Where(t => t.Namespace == ns).Select(t => t.Name).Order().ToList()
            .ShouldBe(["IMilitaryAggregates", "MilitaryEnterpriseCounts"]);
        // Ні осіб, ні підрозділів: id підприємства й цілі лічильники (ADR-0017 — лише агрегати рівня підприємства).
        typeof(Hrm.Modules.HrAdmin.Contracts.Metrics.MilitaryEnterpriseCounts).GetProperties()
            .Where(p => !(p.Name == "EnterpriseId" && p.PropertyType == typeof(Guid)) && p.PropertyType != typeof(int)).Select(p => p.Name).ShouldBeEmpty();
    }

    [Fact]
    public void Hr_admin_contracts_expose_military_only_as_ids_codes_and_dates()
    {
        var contracts = Modules.All.Single(m => m.Name == "HrAdmin").Contracts;
        var allowedStrings = new HashSet<string> { "Area", "Kind", "KindName", "DepartmentName", "Link" };
        foreach (var type in contracts.GetExportedTypes().Where(t => t.Name is "HrMilitaryEvent" or "HrDeadlineStepReached" or "HrControlTaskOpened" or "HrControlPurged"))
            type.GetProperties().Where(p => p.PropertyType == typeof(string) && !allowedStrings.Contains(p.Name)).Select(p => $"{type.Name}.{p.Name}").ShouldBeEmpty();
    }

    [Fact]
    public void Military_fields_notes_and_journal_values_are_sensitive()
    {
        var sensitive = typeof(SensitiveAttribute);
        var domain = Modules.All.Single(m => m.Name == "HrAdmin").Implementation.GetTypes().Where(t => t.Namespace == "Hrm.Modules.HrAdmin.Domain" && t.IsClass).ToList();
        foreach (var (type, property) in new[]
                 {
                     ("MilitaryRecord", "RegistrationStatus"), ("MilitaryRecord", "ServiceStatus"), ("MilitaryRecord", "Reserved"), ("MilitaryRecord", "ReservedFrom"),
                     ("MilitaryRecord", "ReservedUntil"), ("MilitaryRecord", "MobilizedOn"), ("MilitaryRecord", "DemobilizedOn"), ("MilitaryRecord", "Deferred"), ("MilitaryRecord", "DeferredUntil"), ("MilitaryRecord", "Tcc"),
                     ("MilitaryRecord", "ReservationRef"), ("MilitaryChange", "Values"), ("MilitaryChange", "Kind"), ("MilitaryChange", "Fields"), ("ControlTask", "Note")
                 })
            domain.Single(t => t.Name == type).GetProperty(property)!.GetCustomAttributes(sensitive, false).ShouldNotBeEmpty($"{type}.{property} має бути [Sensitive]");
    }

    [Fact]
    public void Every_hr_control_and_military_endpoint_has_a_permission_and_a_feature()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => TestKeys.Apply(b));
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is { } t && (t.StartsWith("/api/v1/hr-control", StringComparison.Ordinal) || t.StartsWith("/api/v1/military", StringComparison.Ordinal)))
            .ToList();
        endpoints.Count.ShouldBeGreaterThanOrEqualTo(22);
        var permissions = ModuleCatalog.All.SelectMany(m => m.Permissions).Select(p => p.Code).ToHashSet();
        var features = ModuleCatalog.All.SelectMany(m => m.Features).Select(f => f.Key).ToHashSet();
        foreach (var endpoint in endpoints)
        {
            var path = endpoint.RoutePattern.RawText!;
            var permission = endpoint.Metadata.GetMetadata<RequirePermissionMetadata>();
            permission.ShouldNotBeNull($"{path}: без RequirePermission");
            permissions.ShouldContain(permission.Permission, $"{path}: дозвіл не зареєстровано");
            var feature = endpoint.Metadata.GetMetadata<RequireFeatureMetadata>();
            feature.ShouldNotBeNull($"{path}: без RequireFeature");
            features.ShouldContain(feature.Key, $"{path}: тогол не зареєстровано");
        }
        // Військові ендпоінти — лише за тоглом hr-military і лише за військовими дозволами.
        foreach (var endpoint in endpoints.Where(e => e.RoutePattern.RawText!.StartsWith("/api/v1/military", StringComparison.Ordinal)))
        {
            endpoint.Metadata.GetMetadata<RequireFeatureMetadata>()!.Key.ShouldBe("hr-military");
            endpoint.Metadata.GetMetadata<RequirePermissionMetadata>()!.Permission.ShouldStartWith("hradmin.military.");
        }
    }

    [Fact]
    public void Hr_admin_graph_edges_are_known_and_the_roles_split_military_from_hr()
    {
        var hrAdmin = Modules.All.Single(m => m.Name == "HrAdmin").Implementation.GetReferencedAssemblies().Select(a => a.Name!)
            .Where(n => n.StartsWith("Hrm.Modules.", StringComparison.Ordinal) && n.EndsWith(".Contracts", StringComparison.Ordinal))
            .Select(n => n["Hrm.Modules.".Length..^".Contracts".Length]).Where(n => n != "HrAdmin").Order().ToList();
        // Compensation — лише ISalaryCheck (ADR-0033).
        hrAdmin.ShouldBe(["Access", "Audit", "Compensation", "Files", "Org", "Processes"]);
        foreach (var forbidden in new[] { "AiTasks", "Psychology", "Onboarding", "Notifications" })
            hrAdmin.ShouldNotContain(forbidden);
    }
}
