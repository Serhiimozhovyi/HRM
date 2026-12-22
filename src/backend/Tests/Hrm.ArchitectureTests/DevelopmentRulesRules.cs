using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Shouldly;

namespace Hrm.ArchitectureTests;

/// <summary>Розвиток персоналу, зріз 2, PR 1 (TDD rules-reserve-idp, «Перевірка → Архітектурні»): тогл і дозволи ендпоінтів, лише id у знімку й подіях тригерів.</summary>
public class DevelopmentRulesRules
{
    private static readonly string[] Prefixes = ["/api/v1/development/programs", "/api/v1/development/program-enrolments", "/api/v1/development/rules", "/api/v1/development/trigger-runs"];

    [Fact]
    public void Program_rule_and_trigger_run_endpoints_require_the_rules_toggle_and_a_development_permission()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => TestKeys.Apply(b));
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => Prefixes.Any(p => e.RoutePattern.RawText!.StartsWith(p, StringComparison.Ordinal))).ToList();
        endpoints.Count.ShouldBe(21);
        foreach (var e in endpoints)
        {
            var path = e.RoutePattern.RawText!;
            var features = e.Metadata.GetOrderedMetadata<RequireFeatureMetadata>().Select(f => f.Key).ToList();
            features.ShouldContain("development", path);
            features.ShouldContain("development.rules", path);
            e.Metadata.GetMetadata<RequirePermissionMetadata>()!.Permission.ShouldStartWith("development.", Case.Sensitive, path);
            e.Metadata.GetMetadata<IEndpointNameMetadata>().ShouldNotBeNull(path);
        }
    }

    [Fact]
    public void Reserve_and_mentor_triggers_only_propose_and_never_assign()
    {
        LearningTriggers.Supported.ShouldBe(["hire", "transfer", "manager", "reserve", "mentor", "newcomer_mentor"]);
        LearningTriggers.Proposed.ShouldBe(["reserve", "mentor"]);
        LearningTriggers.Guarded.Intersect(LearningTriggers.Proposed).ShouldBeEmpty();
        // Рішення не посилається на призначення, а призначення — на рішення: причину-резерв із навчання людини не видно.
        typeof(ReserveProposalDecision).GetProperties().Select(p => p.Name).ShouldNotContain(n => n.Contains("Assignment") || n.Contains("Enrolment"));
    }

    [Fact]
    public void Snapshot_and_trigger_tables_hold_only_ids_codes_and_dates()
    {
        using var db = new DevelopmentDbContextFactory().CreateDbContext([]);
        foreach (var table in new[] { "placement_seen", "trigger_run", "trigger_event", "rule_application" })
        {
            var entity = db.Model.GetEntityTypes().Single(t => t.GetTableName() == table);
            foreach (var p in entity.GetProperties().Where(p => p.ClrType == typeof(string)))
                p.GetColumnName().ShouldBeOneOf(["reason", "status", "trigger", "source_ref", "outcome"], $"{table}: текстова колонка {p.GetColumnName()}");
        }
    }
}
