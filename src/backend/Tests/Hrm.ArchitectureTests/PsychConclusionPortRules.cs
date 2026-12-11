using System.Reflection;
using Hrm.Modules.Recruiting;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Idempotency;
using Hrm.Platform.Security;
using Hrm.Platform.Web;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Shouldly;

namespace Hrm.ArchitectureTests;

/// <summary>
/// Висновок психолога в карті найму (ADR-0024, TDD «Психологія, зріз 2», PR 2): хто реалізує порт <see cref="IPsychAssessmentStatusSource"/>, хто його
/// споживає (перевірка по всіх збірках модулів) і що він може віддати.
/// </summary>
public class PsychConclusionPortRules
{
    private const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    private static IEnumerable<Type> ModuleTypes() =>
        Modules.All.SelectMany(m => new[] { m.Implementation, m.Contracts }).Distinct().SelectMany(a => a.GetTypes());

    [Fact]
    public void Only_psychology_implements_the_conclusion_port()
    {
        var implementations = ModuleTypes().Where(t => !t.IsInterface && typeof(IPsychAssessmentStatusSource).IsAssignableFrom(t)).ToList();
        implementations.ShouldNotBeEmpty();
        implementations.ShouldAllBe(t => t.Assembly.GetName().Name == "Hrm.Modules.Psychology", "порт висновку реалізує лише Psychology");
    }

    /// <summary>Порт (сам чи як IEnumerable) у конструкторі чи полі — лише в карті найму, переході заявки й прийнятті відповідальності.</summary>
    [Fact]
    public void Only_the_hiring_card_the_mover_and_the_acceptance_handler_depend_on_the_conclusion_port()
    {
        static bool IsPort(Type type) =>
            type == typeof(IPsychAssessmentStatusSource)
            || (type.IsGenericType && type.GetGenericArguments().Any(IsPort))
            || (type.IsArray && IsPort(type.GetElementType()!));

        // Машини станів async-методів і замикання (поля з локальними змінними) належать типу, у якому їх оголошено.
        static Type Owner(Type t)
        {
            while (t.DeclaringType is not null && t.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), false)) t = t.DeclaringType;
            return t;
        }

        var consumers = ModuleTypes()
            .Where(t => t.GetConstructors(All).Any(c => c.GetParameters().Any(p => IsPort(p.ParameterType)))
                        || t.GetFields(All).Any(f => IsPort(f.FieldType)))
            .Select(Owner)
            .Where(t => !typeof(IPsychAssessmentStatusSource).IsAssignableFrom(t))
            .Select(t => t.FullName)
            .Distinct()
            .Order()
            .ToList();
        consumers.ShouldBe([
            "Hrm.Modules.Recruiting.Application.AcceptPsychConclusionResponsibilityHandler",
            "Hrm.Modules.Recruiting.Application.ApplicationMover",
            "Hrm.Modules.Recruiting.Application.GetHiringCardHandler"
        ]);
    }

    [Fact]
    public void The_only_free_text_in_the_conclusion_is_the_sensitive_adaptation_notes()
    {
        var strings = typeof(PsychConclusionInfo).GetProperties().Where(p => p.PropertyType == typeof(string)).Select(p => p.Name).Order().ToList();
        // Conclusion і ActivityType — коди; вільний текст — лише рекомендації для адаптації (за тоглом), і вони [Sensitive].
        strings.ShouldBe(["ActivityType", "AdaptationNotes", "Conclusion"]);
        typeof(PsychConclusionInfo).GetProperty(nameof(PsychConclusionInfo.AdaptationNotes))!.GetCustomAttribute<SensitiveAttribute>().ShouldNotBeNull();
        typeof(PsychHiringConclusion).GetProperties().Where(p => p.PropertyType == typeof(string)).Select(p => p.Name).ShouldBe(["State"]);
        new PsychConclusionInfo(Guid.Empty, "conditional", "diagnostics", default, default, 1, null, null, null, null, false, "ТЕКСТ-РЕКОМЕНДАЦІЙ")
            .ToString().ShouldNotContain("ТЕКСТ-РЕКОМЕНДАЦІЙ");
    }

    [Fact]
    public void Acceptance_endpoint_requires_both_permissions_and_the_feature_and_has_no_idempotency()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => TestKeys.Apply(b));
        var endpoint = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Single(e => e.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName == "acceptPsychConclusionResponsibility");
        endpoint.Metadata.GetOrderedMetadata<RequirePermissionMetadata>().Select(m => m.Permission).Order()
            .ShouldBe([RecruitingPermissions.DecisionWrite, RecruitingPermissions.PsychConclusionRead]);
        endpoint.Metadata.GetOrderedMetadata<RequireFeatureMetadata>().Select(m => m.Key).ShouldContain(RecruitingModule.CandidatesFeature.Key);
        endpoint.Metadata.GetMetadata<IdempotencyMetadata>().ShouldBeNull("прийняття відповідальності — без збереженої відповіді ідемпотентності");
    }
}
