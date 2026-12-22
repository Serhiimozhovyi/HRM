using System.Reflection;
using Hrm.Modules.Development.Application;
using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Shouldly;

namespace Hrm.ArchitectureTests;

/// <summary>
/// Розвиток персоналу, зріз 2, PR 2 (TDD rules-reserve-idp, «Перевірка → Архітектурні»): ендпоінти резерву — тогл і дозволи резерву, обґрунтування й
/// коментарі — [Sensitive], подій резерву немає (номінація не може дійти до працівника чи наставника), у таблицях — лише id, коди, дати й шифр.
/// </summary>
public class DevelopmentReserveRules
{
    private static readonly string[] Allowed = ["development.reserve.read", "development.reserve.manage"];

    [Fact]
    public void Reserve_endpoints_require_the_reserve_toggle_and_only_reserve_permissions()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => TestKeys.Apply(b));
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith("/api/v1/development/reserve", StringComparison.Ordinal)).ToList();
        endpoints.Count.ShouldBe(14);
        foreach (var e in endpoints)
        {
            var path = e.RoutePattern.RawText!;
            var features = e.Metadata.GetOrderedMetadata<RequireFeatureMetadata>().Select(f => f.Key).ToList();
            features.ShouldContain("development", path);
            features.ShouldContain("development.reserve", path);
            var any = e.Metadata.GetMetadata<RequireAnyPermissionMetadata>()?.Permissions ?? [e.Metadata.GetMetadata<RequirePermissionMetadata>()!.Permission];
            foreach (var p in any) p.ShouldBeOneOf(Allowed, path);
            e.Metadata.GetMetadata<IEndpointNameMetadata>().ShouldNotBeNull(path);
            // Зміни веде лише reserve.manage: керівник (reserve.read) не створює, не переглядає й не закриває.
            var method = e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods[0];
            if (method != "GET") any.ShouldBe(["development.reserve.manage"], path);
        }
    }

    [Fact]
    public void Justification_and_comments_are_sensitive_in_entities_and_request_bodies()
    {
        typeof(Nomination).GetProperty(nameof(Nomination.Justification))!.GetCustomAttribute<SensitiveAttribute>().ShouldNotBeNull();
        typeof(Nomination).GetProperty(nameof(Nomination.CloseComment))!.GetCustomAttribute<SensitiveAttribute>().ShouldNotBeNull();
        typeof(NominationReview).GetProperty(nameof(NominationReview.Comment))!.GetCustomAttribute<SensitiveAttribute>().ShouldNotBeNull();
        typeof(ReserveNominationBody).GetProperty(nameof(ReserveNominationBody.Justification))!.GetCustomAttribute<SensitiveAttribute>().ShouldNotBeNull();
        typeof(ReserveReviewBody).GetProperty(nameof(ReserveReviewBody.Comment))!.GetCustomAttribute<SensitiveAttribute>().ShouldNotBeNull();
        typeof(ReserveCloseBody).GetProperty(nameof(ReserveCloseBody.Comment))!.GetCustomAttribute<SensitiveAttribute>().ShouldNotBeNull();
    }

    [Fact]
    public void There_are_no_reserve_events_so_a_nomination_never_reaches_the_reservist_or_the_mentor()
    {
        var contracts = typeof(Hrm.Modules.Development.Contracts.AssemblyMarker).Assembly;
        var events = contracts.GetTypes().Where(t => typeof(IIntegrationEvent).IsAssignableFrom(t) && !t.IsAbstract).ToList();
        events.ShouldNotBeEmpty();
        foreach (var t in events)
        {
            var name = t.GetCustomAttribute<IntegrationEventAttribute>()?.Name ?? t.Name;
            name.ShouldNotContain("reserve", Case.Insensitive);
            name.ShouldNotContain("nomination", Case.Insensitive);
            name.ShouldNotContain("successor", Case.Insensitive);
            name.ShouldNotContain("mentor", Case.Insensitive);
            t.GetProperties().Select(p => p.Name).ShouldNotContain(n => n.Contains("Nomination") || n.Contains("KeyPosition") || n.Contains("Mentor"), t.Name);
        }
        // Сутності резерву не мають методів, що піднімають події (Raise — protected у Entity): у класах немає власних Raise*.
        foreach (var t in new[] { typeof(KeyPosition), typeof(Nomination), typeof(NominationReview), typeof(ReserveProposalDecision) })
            t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Select(m => m.Name).ShouldNotContain(n => n.StartsWith("Raise"), t.Name);
    }

    [Fact]
    public void Reserve_entities_are_not_written_to_the_generic_change_log()
    {
        // audit.change_log читають ролі з audit.read.all без області й без виключення себе: резерв туди не пишеться (власний слід змін — поля модуля).
        using var db = new DevelopmentDbContextFactory().CreateDbContext([]);
        foreach (var type in new[] { typeof(KeyPosition), typeof(Nomination), typeof(NominationReview), typeof(ReserveProposalDecision) })
            db.ShouldAudit(db.Entry(System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type))).ShouldBeFalse(type.Name);
        db.ShouldAudit(db.Entry(System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Course)))).ShouldBeTrue();
    }

    [Fact]
    public void Reserve_tables_hold_only_ids_codes_dates_a_short_note_and_ciphertext()
    {
        using var db = new DevelopmentDbContextFactory().CreateDbContext([]);
        var allowed = new Dictionary<string, string[]>
        {
            ["key_position"] = ["status", "note"],
            ["nomination"] = ["readiness", "source", "status", "closed_reason", "justification", "close_comment"],
            ["nomination_review"] = ["readiness", "comment"],
            ["reserve_proposal_decision"] = ["decision"]
        };
        foreach (var (table, columns) in allowed)
        {
            var entity = db.Model.GetEntityTypes().Single(t => t.GetTableName() == table);
            foreach (var p in entity.GetProperties().Where(p => p.ClrType == typeof(string)))
                p.GetColumnName().ShouldBeOneOf(columns, $"{table}: текстова колонка {p.GetColumnName()}");
        }
    }
}
