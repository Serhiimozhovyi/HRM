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
/// Розвиток персоналу, зріз 2, PR 3 (TDD rules-reserve-idp, «Перевірка → Архітектурні»): ендпоінти ІПР — тогл і дозволи ІПР, тексти цілей, дій і коментарів —
/// [Sensitive], події ІПР — лише id і дати, ІПР не пишеться в загальний журнал змін, у таблицях — лише id, коди, дати, назва плану й шифр.
/// </summary>
public class DevelopmentPlanRules
{
    [Fact]
    public void Plan_endpoints_require_the_idp_toggle_and_only_idp_or_self_permissions()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => TestKeys.Apply(b));
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith("/api/v1/development/idps", StringComparison.Ordinal)
                        || e.RoutePattern.RawText!.StartsWith("/api/v1/development/me/idp", StringComparison.Ordinal)).ToList();
        endpoints.Count.ShouldBe(12);
        foreach (var e in endpoints)
        {
            var path = e.RoutePattern.RawText!;
            var features = e.Metadata.GetOrderedMetadata<RequireFeatureMetadata>().Select(f => f.Key).ToList();
            features.ShouldContain("development", path);
            features.ShouldContain("development.idp", path);
            var permission = e.Metadata.GetMetadata<RequirePermissionMetadata>()!.Permission;
            // Свій план — лише автентифікація (access.me.read у кожної ролі) і зв'язок з особою (Q-194).
            permission.ShouldBe(path.Contains("/me/idp", StringComparison.Ordinal) ? "access.me.read" : "development.idp.manage", path);
            e.Metadata.GetMetadata<IEndpointNameMetadata>().ShouldNotBeNull(path);
        }
    }

    [Fact]
    public void Goal_action_and_review_texts_are_sensitive_in_entities_and_request_bodies()
    {
        typeof(IdpGoal).GetProperty(nameof(IdpGoal.Title))!.GetCustomAttribute<SensitiveAttribute>().ShouldNotBeNull();
        typeof(IdpAction).GetProperty(nameof(IdpAction.Title))!.GetCustomAttribute<SensitiveAttribute>().ShouldNotBeNull();
        typeof(IdpReview).GetProperty(nameof(IdpReview.Comment))!.GetCustomAttribute<SensitiveAttribute>().ShouldNotBeNull();
        typeof(DevelopmentPlanGoalBody).GetProperty(nameof(DevelopmentPlanGoalBody.Title))!.GetCustomAttribute<SensitiveAttribute>().ShouldNotBeNull();
        typeof(DevelopmentPlanActionBody).GetProperty(nameof(DevelopmentPlanActionBody.Title))!.GetCustomAttribute<SensitiveAttribute>().ShouldNotBeNull();
        typeof(DevelopmentPlanReviewBody).GetProperty(nameof(DevelopmentPlanReviewBody.Comment))!.GetCustomAttribute<SensitiveAttribute>().ShouldNotBeNull();
        typeof(DevelopmentPlanCommentBody).GetProperty(nameof(DevelopmentPlanCommentBody.Comment))!.GetCustomAttribute<SensitiveAttribute>().ShouldNotBeNull();
    }

    [Fact]
    public void Plan_events_carry_only_ids_and_dates()
    {
        var contracts = typeof(Hrm.Modules.Development.Contracts.AssemblyMarker).Assembly;
        var events = contracts.GetTypes().Where(t => typeof(IIntegrationEvent).IsAssignableFrom(t) && !t.IsAbstract)
            .Where(t => (t.GetCustomAttribute<IntegrationEventAttribute>()?.Name ?? "") is "development.idp-activated" or "development.idp-updated" or "development.idp-review-due"
                or "development.plans-purged").ToList();
        events.Count.ShouldBe(4);
        var allowed = new[] { typeof(Guid), typeof(DateOnly), typeof(IReadOnlyList<Guid>) };
        foreach (var t in events)
            foreach (var p in t.GetProperties())
                p.PropertyType.ShouldBeOneOf(allowed, $"{t.Name}.{p.Name}");
    }

    [Fact]
    public void Plan_entities_are_not_written_to_the_generic_change_log()
    {
        // idp.nomination_id зв'язує особу з резервом, а audit.change_log читають ролі audit.read.all без області: ІПР туди не пишеться.
        using var db = new DevelopmentDbContextFactory().CreateDbContext([]);
        foreach (var type in new[] { typeof(Idp), typeof(IdpGoal), typeof(IdpAction), typeof(IdpReview) })
            db.ShouldAudit(db.Entry(System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type))).ShouldBeFalse(type.Name);
    }

    [Fact]
    public void Plan_tables_hold_only_ids_codes_dates_the_plan_title_and_ciphertext()
    {
        using var db = new DevelopmentDbContextFactory().CreateDbContext([]);
        var allowed = new Dictionary<string, string[]>
        {
            ["idp"] = ["title", "status", "cancel_reason"],
            ["idp_goal"] = ["title", "status"],
            ["idp_action"] = ["kind", "title", "status", "done_by"],
            ["idp_review"] = ["comment"]
        };
        foreach (var (table, columns) in allowed)
        {
            var entity = db.Model.GetEntityTypes().Single(t => t.GetTableName() == table);
            foreach (var p in entity.GetProperties().Where(p => p.ClrType == typeof(string)))
                p.GetColumnName().ShouldBeOneOf(columns, $"{table}: текстова колонка {p.GetColumnName()}");
        }
    }

    [Fact]
    public void The_employee_view_never_carries_a_nomination_or_warnings()
    {
        var names = typeof(MyDevelopmentPlanDto).GetProperties().Select(p => p.Name).ToList();
        names.ShouldNotContain(n => n.Contains("Nomination", StringComparison.OrdinalIgnoreCase) || n.Contains("Warning", StringComparison.OrdinalIgnoreCase)
                                    || n.Contains("Reserve", StringComparison.OrdinalIgnoreCase) || n.Contains("Department", StringComparison.OrdinalIgnoreCase));
        typeof(MyDevelopmentPlansDto).GetProperties().Select(p => p.Name).ShouldNotContain(n => n.Contains("Nomination", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Plan_notifications_never_carry_the_plan_title()
    {
        // Назва плану — вільний текст (може згадати резерв чи ПД): у листах і повідомленнях її немає (рев'ю PR 3).
        typeof(Hrm.Modules.Development.Contracts.LearningPlanNotice).GetProperties().Select(p => p.Name).ShouldNotContain(n => n.Contains("Title", StringComparison.Ordinal));
        Hrm.Modules.Notifications.Contracts.DevelopmentTemplateCodes.AllowedModelKeys.ShouldNotContain("plan");
    }
}
