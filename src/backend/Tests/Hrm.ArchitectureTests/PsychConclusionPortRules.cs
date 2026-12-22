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

    /// <summary>
    /// Порт (сам чи як IEnumerable) — лише в карті найму, переході заявки й прийнятті відповідальності. Споживачем вважається тип, у якого порт є
    /// в параметрі конструктора чи методу (зокрема лямбди), полі, локальній змінній чи типі результату, або в IL якого є виклик члена порту,
    /// generic-виклик із портом в аргументі типу (<c>GetService&lt;IPsychAssessmentStatusSource&gt;</c>) чи <c>typeof</c> порту (<c>GetService(typeof(...))</c>).
    /// </summary>
    [Fact]
    public void Only_the_hiring_card_the_mover_and_the_acceptance_handler_depend_on_the_conclusion_port()
    {
        static bool IsPort(Type? type) =>
            type is not null
            && (type == typeof(IPsychAssessmentStatusSource)
                || (type.IsGenericType && type.GetGenericArguments().Any(IsPort))
                || ((type.IsArray || type.IsByRef) && IsPort(type.GetElementType())));

        // Машини станів async-методів і замикання (поля з локальними змінними) належать типу, у якому їх оголошено.
        static Type Owner(Type t)
        {
            while (t.DeclaringType is not null && t.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), false)) t = t.DeclaringType;
            return t;
        }

        static bool CallsPort(MethodBase callee) =>
            IsPort(callee.DeclaringType)
            || (callee is MethodInfo { IsGenericMethod: true } g && g.GetGenericArguments().Any(IsPort));

        static bool UsesPort(MethodBase m) =>
            m.GetParameters().Any(p => IsPort(p.ParameterType))
            || (m is MethodInfo mi && IsPort(mi.ReturnType))
            || (m.GetMethodBody()?.LocalVariables.Any(l => IsPort(l.LocalType)) ?? false)
            || DependencyRules.Callees(m).Any(CallsPort)
            || TypeTokens(m).Any(t => IsPort(t));

        var consumers = ModuleTypes()
            .Where(t => t.GetConstructors(All).Cast<MethodBase>().Concat(t.GetMethods(All)).Any(UsesPort)
                        || t.GetFields(All).Any(f => IsPort(f.FieldType)))
            .Select(Owner)
            .Where(t => !typeof(IPsychAssessmentStatusSource).IsAssignableFrom(t))
            .Select(t => t.FullName)
            .Distinct()
            .Order()
            .ToList();
        consumers.ShouldBe([
            // Реєстрація реалізації в DI (AddScoped<IPsychAssessmentStatusSource, PsychConclusionSource>) — не споживання.
            "Hrm.Modules.Psychology.PsychologyModule",
            "Hrm.Modules.Recruiting.Application.AcceptPsychConclusionResponsibilityHandler",
            "Hrm.Modules.Recruiting.Application.ApplicationMover",
            "Hrm.Modules.Recruiting.Application.GetHiringCardHandler"
        ]);
    }

    /// <summary>Сама перевірка бачить і виклик через сервіс-провайдер, і параметр лямбди.</summary>
    [Fact]
    public void Port_usage_analysis_detects_service_locator_and_lambda_parameters()
    {
        var types = typeof(PortUsageSamples).GetNestedTypes(All).Prepend(typeof(PortUsageSamples)).ToList();
        var methods = types.SelectMany(t => t.GetMethods(All).Cast<MethodBase>()).ToList();
        DependencyRules.Callees(methods.Single(m => m.Name == nameof(PortUsageSamples.Locate)))
            .Any(c => c is MethodInfo { IsGenericMethod: true } g && g.GetGenericArguments().Contains(typeof(IPsychAssessmentStatusSource))).ShouldBeTrue();
        TypeTokens(methods.Single(m => m.Name == nameof(PortUsageSamples.LocateByType))).ShouldContain(typeof(IPsychAssessmentStatusSource));
        methods.SelectMany(DependencyRules.Callees).ShouldContain(c => c.DeclaringType == typeof(IPsychAssessmentStatusSource), "виклик члена порту в лямбді");
        methods.Where(m => m.GetParameters().Any(p => p.ParameterType == typeof(IPsychAssessmentStatusSource))).ShouldNotBeEmpty("параметр лямбди");
    }

    /// <summary>Типи з <c>ldtoken</c> (<c>typeof</c>) у тілі методу.</summary>
    private static IEnumerable<Type> TypeTokens(MethodBase method)
    {
        var il = method.GetMethodBody()?.GetILAsByteArray();
        if (il is null) yield break;
        var typeArgs = method.DeclaringType is { IsGenericType: true } dt ? dt.GetGenericArguments() : null;
        var methodArgs = method is MethodInfo { IsGenericMethod: true } mi ? mi.GetGenericArguments() : null;
        for (var i = 0; i < il.Length - 4; i++)
        {
            if (il[i] != 0xD0) continue;                                                            // ldtoken
            var token = BitConverter.ToInt32(il, i + 1);
            if ((token >> 24) is not (0x01 or 0x02 or 0x1B)) continue;                               // TypeRef, TypeDef, TypeSpec
            Type? type = null;
            try { type = method.Module.ResolveType(token, typeArgs, methodArgs); }
            catch (ArgumentException) { }
            catch (BadImageFormatException) { }
            if (type is not null) yield return type;
        }
    }

    private static class PortUsageSamples
    {
        public static object? Locate(IServiceProvider sp) => sp.GetService<IPsychAssessmentStatusSource>();
        public static object? LocateByType(IServiceProvider sp) => sp.GetService(typeof(IPsychAssessmentStatusSource));
        public static Func<IPsychAssessmentStatusSource, Task<PsychFinalPresence?>> Lambda() => source => source.HasFinal(Guid.Empty);
    }

    [Fact]
    public void The_only_free_text_in_the_conclusion_is_the_sensitive_adaptation_notes()
    {
        var strings = typeof(PsychConclusionInfo).GetProperties().Where(p => p.PropertyType == typeof(string)).Select(p => p.Name).Order().ToList();
        // Conclusion і ActivityType — коди; вільний текст — лише рекомендації для адаптації (за тоглом), і вони [Sensitive].
        strings.ShouldBe(["ActivityType", "AdaptationNotes", "Conclusion"]);
        typeof(PsychConclusionInfo).GetProperty(nameof(PsychConclusionInfo.AdaptationNotes))!.GetCustomAttribute<SensitiveAttribute>().ShouldNotBeNull();
        typeof(PsychHiringConclusion).GetProperties().Where(p => p.PropertyType == typeof(string)).Select(p => p.Name).ShouldBe(["State"]);
        new PsychConclusionInfo(Guid.Empty, "conditional", "diagnostics", default, default, 1, null, null, null, null, false, true, "ТЕКСТ-РЕКОМЕНДАЦІЙ")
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
