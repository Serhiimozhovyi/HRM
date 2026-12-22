using System.Reflection;
using Hrm.Modules.Reports;
using Hrm.Modules.Reports.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace Hrm.ArchitectureTests;

/// <summary>Правила модуля Reports (ADR-0022, TDD hr-metrics-payroll, «Перевірка → Архітектурні»).</summary>
public class ReportsRules
{
    private static Assembly Reports => typeof(ReportsModule).Assembly;

    [Fact]
    public void Military_aggregates_are_used_only_by_reports()
    {
        var contract = typeof(Hrm.Modules.HrAdmin.Contracts.Metrics.IMilitaryAggregates);
        foreach (var module in Modules.All.Where(m => m.Name is not ("HrAdmin" or "Reports")))
            foreach (var assembly in new[] { module.Implementation, module.Contracts })
                ReferencedTypeNames(assembly).Where(t => t.Namespace == contract.Namespace).ShouldBeEmpty($"IMilitaryAggregates бере лише Reports, а не {module.Name}");
        ReferencedTypeNames(Reports).Select(t => t.Name).ShouldContain(contract.Name);
    }

    [Fact]
    public void Reports_tables_have_no_money_columns()
    {
        using var db = new ReportsDbContextFactory().CreateDbContext([]);
        var columns = db.Model.GetEntityTypes().Where(e => e.ClrType.Namespace == "Hrm.Modules.Reports.Domain").SelectMany(e => e.GetProperties().Select(p => $"{e.GetTableName()}.{p.GetColumnName()}")).ToList();
        columns.ShouldNotBeEmpty();
        foreach (var word in new[] { "salary", "amount", "sum", "pay", "wage", "bonus" })
            columns.Where(c => c.Contains(word, StringComparison.OrdinalIgnoreCase)).ShouldBeEmpty($"у схемі reports немає сум ({word})");
    }

    [Fact]
    public void Vacancy_facts_carry_no_salary()
    {
        typeof(Hrm.Modules.Recruiting.Contracts.VacancyFact).GetProperties().Select(p => p.Name)
            .Where(n => n.Contains("salary", StringComparison.OrdinalIgnoreCase) || n.Contains("pay", StringComparison.OrdinalIgnoreCase)).ShouldBeEmpty();
        typeof(Hrm.Modules.Recruiting.Contracts.VacancyFact).GetProperties().Select(p => p.Name).Order().ToList()
            .ShouldBe(["ClosedOn", "DepartmentId", "Hired", "OpenedOn", "Openings", "VacancyId"]);
    }

    [Fact]
    public void Exit_reason_in_the_snapshot_is_sensitive()
    {
        typeof(Hrm.Modules.Reports.Domain.EmploymentMonth).GetProperty("ExitReason")!.GetCustomAttribute<SensitiveAttribute>().ShouldNotBeNull();
        typeof(Hrm.Modules.Onboarding.Contracts.SeparationFact).GetProperty("ReasonCode")!.GetCustomAttribute<SensitiveAttribute>().ShouldNotBeNull();
    }

    [Fact]
    public void Snapshot_rows_have_no_names_of_people()
    {
        var snapshot = Reports.GetTypes().Where(t => t.Namespace == "Hrm.Modules.Reports.Domain" && t.Name.EndsWith("Month", StringComparison.Ordinal)).ToList();
        snapshot.Count.ShouldBe(7);
        foreach (var type in snapshot)
            type.GetProperties().Select(p => p.Name).Where(n => n is "LastName" or "FirstName" or "MiddleName" or "Email" or "TaxId" or "FullName").ShouldBeEmpty(type.Name);
    }

    [Fact]
    public void Raw_delete_and_copy_sql_live_only_in_the_snapshot_writer()
    {
        var writer = Reports.GetType("Hrm.Modules.Reports.Infrastructure.SnapshotWriter", throwOnError: true)!;
        foreach (var type in Reports.GetTypes())
        {
            var top = type;
            while (top.DeclaringType is not null) top = top.DeclaringType;
            if (top == writer) continue;
            foreach (var s in Literals(type))
            {
                var text = s.TrimStart().ToLowerInvariant();
                (text.StartsWith("delete ", StringComparison.Ordinal) || text.StartsWith("copy ", StringComparison.Ordinal) || text.Contains(" delete from "))
                    .ShouldBeFalse($"{type.FullName}: сирий delete/COPY поза SnapshotWriter");
            }
        }
        Literals(writer).Concat(writer.GetNestedTypes(BindingFlags.NonPublic).SelectMany(Literals))
            .ShouldContain(s => s.StartsWith("COPY reports.employment_month", StringComparison.Ordinal));
    }

    [Fact]
    public void Reports_event_names_are_stable_and_carry_no_text()
    {
        var events = typeof(Hrm.Modules.Reports.Contracts.AssemblyMarker).Assembly.GetExportedTypes()
            .Where(t => t.GetCustomAttribute<IntegrationEventAttribute>() is not null).ToList();
        events.Select(t => t.GetCustomAttribute<IntegrationEventAttribute>()!.Name).Order().ToList()
            .ShouldBe(["reports.alert-closed", "reports.alert-opened", "reports.snapshot-built", "reports.snapshot-rebuild-requested"]);
        // Рядок у подіях — лише код правила алерту (з переліку HrMetricAlertCodes), без назв, імен і сум.
        foreach (var e in events)
            e.GetProperties().Where(p => p.PropertyType == typeof(string) && !(e == typeof(Hrm.Modules.Reports.Contracts.HrMetricAlertOpened) && p.Name == "Code"))
                .Select(p => $"{e.Name}.{p.Name}").ShouldBeEmpty();
        typeof(Hrm.Modules.Reports.Contracts.HrMetricAlertOpened).GetProperties().Select(p => p.Name).Order().ToList()
            .ShouldBe(["AlertId", "Code", "DepartmentId", "EnterpriseId"]);
    }

    [Fact]
    public void Every_reports_endpoint_requires_both_toggles_and_a_permission()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => TestKeys.Apply(b));
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().Where(e => e.RoutePattern.RawText is { } t && t.StartsWith("/api/v1/reports", StringComparison.Ordinal)).ToList();
        endpoints.Count.ShouldBe(12);
        foreach (var e in endpoints)
        {
            var toggles = e.Metadata.GetOrderedMetadata<Hrm.Platform.Security.RequireFeatureMetadata>().Select(m => m.Key).ToList();
            toggles.ShouldContain("reports", e.DisplayName);
            toggles.ShouldContain("reports.hr-metrics", e.DisplayName);
            if (e.RoutePattern.RawText!.Contains("/alerts", StringComparison.Ordinal)) toggles.ShouldContain("reports.alerts", e.DisplayName);
            if (e.RoutePattern.RawText!.Contains("/military-quotas", StringComparison.Ordinal)) toggles.ShouldContain("reports.military", e.DisplayName);
            e.Metadata.GetMetadata<Hrm.Platform.Security.RequirePermissionMetadata>().ShouldNotBeNull(e.DisplayName);
        }
    }

    /// <summary>Рядкові літерали (<c>ldstr</c>) у тілах методів типу.</summary>
    internal static IEnumerable<string> Literals(Type type)
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        foreach (var method in type.GetMethods(all).Cast<MethodBase>().Concat(type.GetConstructors(all)))
        {
            var il = method.GetMethodBody()?.GetILAsByteArray();
            if (il is null) continue;
            for (var i = 0; i + 4 < il.Length; i++)
            {
                if (il[i] != 0x72 || il[i + 4] != 0x70) continue;
                string? value = null;
                try { value = method.Module.ResolveString(BitConverter.ToInt32(il, i + 1)); }
                catch (ArgumentException) { }
                if (value is not null) yield return value;
            }
        }
    }

    internal static IEnumerable<(string Namespace, string Name)> ReferencedTypeNames(Assembly assembly)
    {
        using var stream = File.OpenRead(assembly.Location);
        using var pe = new System.Reflection.PortableExecutable.PEReader(stream);
        var reader = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
        var result = new List<(string, string)>();
        foreach (var handle in reader.TypeReferences)
        {
            var type = reader.GetTypeReference(handle);
            result.Add((reader.GetString(type.Namespace), reader.GetString(type.Name)));
        }
        return result;
    }
}
