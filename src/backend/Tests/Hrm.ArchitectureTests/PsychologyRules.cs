using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Hrm.Modules.Psychology;
using Hrm.Modules.Psychology.Domain;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Hrm.Platform.Web;
using System.Reflection.Metadata.Ecma335;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Shouldly;

namespace Hrm.ArchitectureTests;

/// <summary>Ізоляція Psychology (ADR-0014, SDR-0001): які модулі її бачать, куди йдуть її події й дані.</summary>
public class PsychologyRules
{
    private static IReadOnlyCollection<string> ReferencedHrm(Assembly assembly) =>
        assembly.GetReferencedAssemblies().Select(a => a.Name!).Where(n => n.StartsWith("Hrm.", StringComparison.Ordinal)).ToList();

    [Fact]
    public void Psychology_references_only_org_access_and_notifications_contracts()
    {
        var psychology = Modules.All.Single(m => m.Name == "Psychology").Implementation;
        var modules = ReferencedHrm(psychology).Where(n => n.StartsWith("Hrm.Modules.", StringComparison.Ordinal)).Where(n => n != psychology.GetName().Name).ToList();
        // Psychology не бачить AiTasks, Audit, реалізацію Recruiting і чужих реалізацій. Recruiting.Contracts — лише черга
        // кандидатів psych_check (ADR-0024, зріз 2); Files.Contracts — лише файли бібліотеки матеріалів (ADR-0035).
        modules.Order().ToList().ShouldBe(
            ["Hrm.Modules.Access.Contracts", "Hrm.Modules.Files.Contracts", "Hrm.Modules.Notifications.Contracts", "Hrm.Modules.Org.Contracts", "Hrm.Modules.Recruiting.Contracts"]);
    }

    [Fact]
    public void Psychology_uses_only_the_psych_check_queue_and_the_conclusion_port_from_recruiting_contracts()
    {
        // Зріз 2: з Recruiting.Contracts — лише черга (IPsychCheckDirectory), код етапу й статуси заявки (PR 1) і порт висновку, який Psychology
        // реалізує (PR 2, ADR-0024). Ні подій воронки, ні IApplicationDirectory, ні контактів кандидата.
        using var stream = File.OpenRead(typeof(PsychologyModule).Assembly.Location);
        using var pe = new PEReader(stream);
        var reader = pe.GetMetadataReader();
        var used = reader.TypeReferences.Select(h => reader.GetTypeReference(h))
            .Where(t => reader.GetString(t.Namespace) == "Hrm.Modules.Recruiting.Contracts")
            .Select(t => reader.GetString(t.Name)).Distinct().Order().ToList();
        used.ShouldBeSubsetOf(["ApplicationStatuses", "IPsychAssessmentStatusSource", "IPsychCheckDirectory", "PsychCheckCandidate", "PsychConclusionErrors",
            "PsychConclusionInfo", "PsychConclusionStates", "PsychFinalPresence", "PsychHiringConclusion", "PsychTransitionVerdict", "RecruitingStages"]);
        used.ShouldContain("IPsychCheckDirectory");
        used.ShouldContain("IPsychAssessmentStatusSource");
    }

    [Fact]
    public void Psychology_uses_files_only_for_the_materials_library()
    {
        // ADR-0035: сховище файлів бачить лише MaterialService; дані консультацій, карток і заходів у Files не потрапляють.
        var psychology = typeof(PsychologyModule).Assembly;
        const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        psychology.GetTypes()
            .Where(t => t.GetConstructors(all).SelectMany(c => c.GetParameters()).Any(p => p.ParameterType == typeof(Hrm.Modules.Files.Contracts.IFileStore)))
            .Select(t => t.Name).ShouldBe(["MaterialService"]);
        using var stream = File.OpenRead(psychology.Location);
        using var pe = new PEReader(stream);
        var reader = pe.GetMetadataReader();
        reader.TypeReferences.Select(h => reader.GetTypeReference(h))
            .Where(t => reader.GetString(t.Namespace) == "Hrm.Modules.Files.Contracts")
            .Select(t => reader.GetString(t.Name)).Distinct()
            .ShouldBeSubsetOf(["FileContent", "FileOwner", "FileUploadRules", "IFileStore", "StoredFile"]);
        // Спільний getFile пише в аудит, хто завантажив файл, тож політики для цих файлів немає (404).
        psychology.GetTypes().Where(t => typeof(Hrm.Modules.Files.Contracts.IFileAccessPolicy).IsAssignableFrom(t)).ShouldBeEmpty();
    }

    [Fact]
    public void No_other_module_references_psychology()
    {
        foreach (var module in Modules.All.Where(m => m.Name != "Psychology"))
        {
            ReferencedHrm(module.Implementation).Where(n => n.StartsWith("Hrm.Modules.Psychology", StringComparison.Ordinal))
                .ShouldBeEmpty($"{module.Name} посилається на Psychology");
            ReferencedHrm(module.Contracts).Where(n => n.StartsWith("Hrm.Modules.Psychology", StringComparison.Ordinal))
                .ShouldBeEmpty($"Contracts {module.Name} посилаються на Psychology");
        }
    }

    [Fact]
    public void Psychology_contracts_expose_no_data_types()
    {
        // Дані психологічної підтримки назовні не віддаються: у Contracts лише маркер збірки.
        Modules.All.Single(m => m.Name == "Psychology").Contracts.GetExportedTypes().Select(t => t.Name).ShouldBe(["AssemblyMarker"]);
    }

    [Fact]
    public void Psychology_events_are_local_and_not_in_the_global_registry()
    {
        var events = typeof(PsychologyModule).Assembly.GetTypes().Where(t => typeof(IIntegrationEvent).IsAssignableFrom(t) && !t.IsAbstract).ToList();
        events.ShouldNotBeEmpty();
        events.ShouldAllBe(t => typeof(ILocalIntegrationEvent).IsAssignableFrom(t), "події Psychology — лише локальні (psych.outbox_message)");

        // Навіть після повної реєстрації модулів у глобальному реєстрі немає жодної події Psychology.
        _ = ModuleCatalog.All;
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => TestKeys.Apply(b));
        _ = factory.Services;
        foreach (var type in events) IntegrationEventRegistry.Resolve(type.GetCustomAttribute<IntegrationEventAttribute>()!.Name).ShouldBeNull(type.Name);
        typeof(BookingCreated).GetInterfaces().ShouldContain(typeof(ILocalIntegrationEvent));
    }

    [Fact]
    public void Only_psychology_uses_the_hrm_psych_connection_string()
    {
        foreach (var module in Modules.All)
        {
            var literals = UserStrings(module.Implementation);
            if (module.Name == "Psychology") literals.ShouldContain("HrmPsych");
            else literals.ShouldNotContain("HrmPsych", $"{module.Name} читає рядок підключення HrmPsych");
        }
    }

    [Fact]
    public void Psychology_permissions_are_declared_only_by_psychology_and_the_isolated_ones_are_flagged()
    {
        var all = ModuleCatalog.All.SelectMany(m => m.Permissions.Select(p => (Module: m.Name, Permission: p))).ToList();
        all.Where(x => x.Permission.Code.StartsWith("psych.", StringComparison.Ordinal)).ShouldAllBe(x => x.Module == "Psychology");
        all.Where(x => x.Module == "Psychology").Single(x => x.Permission.Code == PsychologyPermissions.Workspace).Permission.Isolated.ShouldBeTrue();
        all.Where(x => x.Module == "Psychology").Single(x => x.Permission.Code == PsychologyPermissions.StaffManage).Permission.Isolated.ShouldBeTrue();
        // Поза Psychology ізольований рівно один дозвіл — висновок психолога в карті найму (ADR-0024): гранти лише міграцією Access.
        all.Where(x => x.Module != "Psychology" && x.Permission.Isolated).Select(x => (x.Module, x.Permission.Code)).ToList()
            .ShouldBe([("Recruiting", Hrm.Modules.Recruiting.RecruitingPermissions.PsychConclusionRead)]);
        // Виняток із перевірки «підмножини» під час призначення ролі — рівно цей дозвіл; жоден psych.* його не має.
        all.Where(x => x.Permission.GrantedWithRole).Select(x => (x.Module, x.Permission.Code, x.Permission.Isolated)).ToList()
            .ShouldBe([("Recruiting", Hrm.Modules.Recruiting.RecruitingPermissions.PsychConclusionRead, true)]);
    }

    [Fact]
    public void Every_psych_endpoint_has_permission_and_feature_metadata_and_never_the_agent_scheme()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => TestKeys.Apply(b));
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/api/v1/psych", StringComparison.OrdinalIgnoreCase) == true).ToList();
        endpoints.Count.ShouldBeGreaterThanOrEqualTo(30);
        var registered = new PsychologyModule().Permissions.Select(p => p.Code).ToHashSet();
        foreach (var endpoint in endpoints)
        {
            var name = endpoint.RoutePattern.RawText;
            var permission = endpoint.Metadata.GetMetadata<RequirePermissionMetadata>();
            permission.ShouldNotBeNull($"{name} без RequirePermission");
            registered.ShouldContain(permission.Permission, name);
            var features = endpoint.Metadata.GetOrderedMetadata<RequireFeatureMetadata>().Select(f => f.Key).ToList();
            features.ShouldContain(PsychologyModule.Main.Key, $"{name} без тоглу psych");
            // Картки кандидатів (зріз 2): дозвіл кабінету психолога й обидва тогли.
            if (name!.StartsWith("/api/v1/psych/assessments", StringComparison.OrdinalIgnoreCase))
            {
                permission.Permission.ShouldBe(PsychologyPermissions.Workspace, name);
                features.ShouldContain(PsychologyModule.Assessments.Key, $"{name} без тоглу psych.assessments");
            }
        }
        endpoints.Count(e => e.RoutePattern.RawText!.StartsWith("/api/v1/psych/assessments", StringComparison.OrdinalIgnoreCase)).ShouldBe(13);
    }

    [Fact]
    public void Psychology_never_names_platform_outbox_or_the_platform_audit_log()
    {
        var literals = UserStrings(typeof(PsychologyModule).Assembly);
        literals.ShouldNotContain("platform.outbox_message");
        literals.ShouldNotContain("audit.change_log");
    }

    private static HashSet<string> UserStrings(Assembly assembly)
    {
        using var stream = File.OpenRead(assembly.Location);
        using var pe = new PEReader(stream);
        var reader = pe.GetMetadataReader();
        var result = new HashSet<string>(StringComparer.Ordinal);
        var handle = MetadataTokens.UserStringHandle(1);
        while (!handle.IsNil)
        {
            result.Add(reader.GetUserString(handle));
            handle = reader.GetNextHandle(handle);
        }
        return result;
    }
}
