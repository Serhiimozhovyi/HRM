using System.Reflection;
using Hrm.Modules.Development.Application;
using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Hrm.Platform.Web;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Shouldly;

namespace Hrm.ArchitectureTests;

/// <summary>
/// Оцінка 360 (ADR-0029): ендпоінти — тогл і свої дозволи; відповідь не зв'язана з людиною чи часом ні в таблиці, ні в журналі змін, ні в шляху запиту;
/// працівник і керівник не отримують коментарів та оцінювачів; події й повідомлення — без змісту.
/// </summary>
public class AssessmentRules
{
    [Fact]
    public void Endpoints_require_the_assessment_toggle_and_their_own_permissions()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => TestKeys.Apply(b));
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith("/api/v1/development/assessments", StringComparison.Ordinal)
                        || e.RoutePattern.RawText!.StartsWith("/api/v1/development/me/assessments", StringComparison.Ordinal)).ToList();
        endpoints.Count.ShouldBe(30);
        foreach (var e in endpoints)
        {
            var path = e.RoutePattern.RawText!;
            var features = e.Metadata.GetOrderedMetadata<RequireFeatureMetadata>().Select(f => f.Key).ToList();
            features.ShouldContain("development", path);
            features.ShouldContain("development.assessment", path);
            e.Metadata.GetMetadata<RequirePermissionMetadata>()!.Permission.ShouldBe(
                path.Contains("/me/assessments", StringComparison.Ordinal) ? "access.me.read"
                : path.Contains("/assessments/team", StringComparison.Ordinal) ? "development.assessment.read" : "development.assessment.manage", path);
            e.Metadata.GetMetadata<IEndpointNameMetadata>().ShouldNotBeNull(path);
        }
        // Анкета, на яку відповідають, — у тілі: у шляху її записали б журнали запитів поруч із користувачем.
        endpoints.Where(e => e.Metadata.GetMetadata<IEndpointNameMetadata>()!.EndpointName is "submitMyAssessment" or "declineMyAssessment")
            .ShouldAllBe(e => e.RoutePattern.Parameters.Count == 0);
    }

    [Fact]
    public void Answers_have_no_person_time_or_rater_and_are_never_audited()
    {
        using var db = new DevelopmentDbContextFactory().CreateDbContext([]);
        foreach (var type in new[] { typeof(AssessmentAnswerQueueRow), typeof(AssessmentAnswerRow) })
        {
            db.Model.FindEntityType(type)!.GetProperties().Where(p => p.GetColumnName() != "xmin").Select(p => p.GetColumnName())
                .ShouldBe(["id", "subject_id", "role", "payload"], ignoreOrder: true, type.Name);
            type.GetProperty("Payload")!.GetCustomAttribute<SensitiveAttribute>().ShouldNotBeNull();
        }
        foreach (var type in new[] { typeof(AssessmentSubject), typeof(AssessmentRater), typeof(AssessmentAnswerQueueRow), typeof(AssessmentAnswerRow) })
            db.ShouldAudit(db.Entry(System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type))).ShouldBeFalse(type.Name);
    }

    [Fact]
    public void Employee_and_manager_views_carry_no_comments_or_raters()
    {
        foreach (var type in new[] { typeof(MyAssessmentResultDto), typeof(AssessmentTeamCardDto), typeof(AssessmentTeamRowDto), typeof(AssessmentResultDto), typeof(AssessmentGroupScoreDto) })
            type.GetProperties().Select(p => p.Name).ShouldNotContain(n => n.Contains("Comment", StringComparison.Ordinal) || n.Contains("Rater", StringComparison.Ordinal)
                                                                           || n.Contains("Count", StringComparison.Ordinal) || n.Contains("Progress", StringComparison.Ordinal), type.Name);
    }

    [Fact]
    public void Texts_and_scores_in_bodies_are_sensitive()
    {
        foreach (var (type, name) in new[]
                 {
                     (typeof(AssessmentAnswerBody), "Strengths"), (typeof(AssessmentAnswerBody), "Growth"), (typeof(AssessmentScoreBody), "Score"),
                     (typeof(AssessmentConclusionBody), "Conclusion"), (typeof(AssessmentSubject), "Conclusion"), (typeof(AssessmentSubject), "Overall")
                 })
            type.GetProperty(name)!.GetCustomAttribute<SensitiveAttribute>().ShouldNotBeNull($"{type.Name}.{name}");
    }

    [Fact]
    public void Events_carry_only_ids_and_dates()
    {
        var events = typeof(Hrm.Modules.Development.Contracts.AssemblyMarker).Assembly.GetTypes()
            .Where(t => (t.GetCustomAttribute<IntegrationEventAttribute>()?.Name ?? "").StartsWith("development.assessment", StringComparison.Ordinal)).ToList();
        events.Count.ShouldBe(4);
        foreach (var p in events.SelectMany(t => t.GetProperties()))
            p.PropertyType.ShouldBeOneOf(typeof(Guid), typeof(DateOnly), typeof(IReadOnlyList<Guid>));
    }
}
