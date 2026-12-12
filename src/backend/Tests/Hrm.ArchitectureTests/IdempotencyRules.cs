using System.Reflection;
using Hrm.Modules.Recruiting.Application;
using Hrm.Platform.Domain;
using Hrm.Platform.Idempotency;
using Hrm.Platform.Security;
using Hrm.Platform.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Shouldly;

namespace Hrm.ArchitectureTests;

/// <summary>ADR-0019: де дозволено <c>.WithIdempotency</c> і як захищено пошук та види в Recruiting.</summary>
public class IdempotencyRules
{
    private static List<RouteEndpoint> Endpoints(WebApplicationFactory<Program> factory) =>
        factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();

    [Fact]
    public void Idempotency_is_only_on_post_outside_psychology_and_outside_file_endpoints_and_after_permission_and_feature()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => TestKeys.Apply(b));
        var marked = Endpoints(factory).Where(e => e.Metadata.GetMetadata<IdempotencyMetadata>() is not null).ToList();

        marked.Select(e => e.Metadata.GetMetadata<IEndpointNameMetadata>()!.EndpointName).Order().ToList().ShouldBe(["acceptVeteranSuggestion", "addVeteranCaseNote", "applyCandidate", "applyCandidateByContact", "applySettingsBatch", "completeHrEventSteps", "createCandidate", "createDevelopmentPlan", "createHrEvent", "createLearningProgram", "createLearningRule", "createReserveKeyPosition", "createReserveNomination", "createVeteranCase", "createVeteranPost", "createVeteranRequest", "enrolLearningProgram", "rebuildHrMetricSnapshot", "remindExitAssignees", "reviewDevelopmentPlan", "reviewReserveNomination", "runCandidateBulkAction", "startVeteranMonitoringRun"]);
        foreach (var endpoint in marked)
        {
            var path = endpoint.RoutePattern.RawText!;
            endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.ShouldBe(["POST"], path);
            path.ShouldNotStartWith("/api/v1/psych", Case.Insensitive, "Psychology без ідемпотентності: ключ і відповідь не повинні зберігати такі дані");
            endpoint.Metadata.GetMetadata<IAcceptsMetadata>()?.ContentTypes.ShouldNotContain(t => t.StartsWith("multipart/", StringComparison.OrdinalIgnoreCase), path);
            endpoint.Metadata.GetMetadata<RequirePermissionMetadata>().ShouldNotBeNull(path);
            endpoint.Metadata.GetMetadata<RequireFeatureMetadata>().ShouldNotBeNull(path);
        }
    }

    [Fact]
    public void Idempotency_filter_runs_after_the_permission_and_feature_filters()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => TestKeys.Apply(b));
        foreach (var endpoint in Endpoints(factory).Where(e => e.Metadata.GetMetadata<IdempotencyMetadata>() is not null))
        {
            var order = endpoint.Metadata.Select(m => m.GetType().Name).ToList();
            order.IndexOf(nameof(IdempotencyMetadata)).ShouldBeGreaterThan(order.IndexOf(nameof(RequirePermissionMetadata)), endpoint.RoutePattern.RawText);
            order.IndexOf(nameof(IdempotencyMetadata)).ShouldBeGreaterThan(order.IndexOf(nameof(RequireFeatureMetadata)), endpoint.RoutePattern.RawText);
        }
    }

    /// <summary>
    /// Виконує конвеєр ендпоінта без БД і автентифікації: фільтр групи Recruiting (no-store) стоїть першим і ставить заголовок до
    /// перевірок прав і тоглів, тож заголовок видно, навіть якщо далі запит падає.
    /// </summary>
    private sealed class HasBody : Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => true;
    }

    private static async Task<string?> CacheControlOf(WebApplicationFactory<Program> factory, RouteEndpoint endpoint)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Method = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods[0];
        http.Request.ContentType = "application/json";
        http.Request.Body = new MemoryStream("{}"u8.ToArray());
        http.Request.ContentLength = 2;
        http.Features.Set<Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature>(new HasBody());
        http.Response.Body = new MemoryStream();
        foreach (var parameter in endpoint.RoutePattern.Parameters)
            http.Request.RouteValues[parameter.Name] = Guid.NewGuid().ToString();
        http.SetEndpoint(endpoint);
        try { await endpoint.RequestDelegate!(http); }
        catch (Exception) { /* без БД і користувача обробник падає; заголовок уже стоїть */ }
        return http.Response.Headers.CacheControl.ToString();
    }

    [Fact]
    public async Task Search_and_view_endpoints_have_permission_feature_and_no_store_and_search_is_post_so_the_query_never_reaches_a_url()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => TestKeys.Apply(b));
        var byName = Endpoints(factory).Where(e => e.Metadata.GetMetadata<IEndpointNameMetadata>() is not null)
            .ToDictionary(e => e.Metadata.GetMetadata<IEndpointNameMetadata>()!.EndpointName, e => e);
        var names = new[] { "searchCandidates", "listCandidateViews", "createCandidateView", "updateCandidateView", "deleteCandidateView", "copyCandidateView" };
        foreach (var name in names)
        {
            byName.ShouldContainKey(name);
            var e = byName[name];
            e.Metadata.GetMetadata<RequirePermissionMetadata>().ShouldNotBeNull(name);
            e.Metadata.GetMetadata<RequireFeatureMetadata>().ShouldNotBeNull(name);
            (await CacheControlOf(factory, e)).ShouldBe("no-store", name);
        }
        byName["searchCandidates"].Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.ShouldBe(["POST"]);
        byName["searchCandidates"].RoutePattern.Parameters.ShouldBeEmpty("ПІБ, email чи телефон не ходять у URL");
        // Старий GET-список із параметром search застарів: іменa й контактів у URL більше не передаємо.
        byName["listCandidates"].Metadata.GetMetadata<ObsoleteAttribute>().ShouldNotBeNull();
    }

    [Fact]
    public void Search_text_is_sensitive_so_logs_and_audit_never_carry_it()
    {
        typeof(CandidateSearchRequest).GetProperty(nameof(CandidateSearchRequest.Q))!.GetCustomAttribute<SensitiveAttribute>().ShouldNotBeNull();
        new CandidateSearchRequest(null, "Секретний Запит", null, null, null, null, null).ToString().ShouldNotContain("Секретний");
    }

    [Fact]
    public void Psychology_has_no_idempotency_saved_view_or_bulk_types()
    {
        var psychology = Modules.All.Single(m => m.Name == "Psychology").Implementation;
        psychology.GetTypes().Select(t => t.Name).ShouldNotContain(n => n.Contains("Idempotency") || n.Contains("SavedView") || n.Contains("BulkOperation"));
        psychology.GetReferencedAssemblies().Select(a => a.Name!).ShouldNotContain(n => n.Contains("Idempotency"));
    }

    [Fact]
    public void Idempotency_table_is_owned_by_platform_and_is_not_an_audited_entity()
    {
        typeof(IdempotencyKey).BaseType.ShouldBe(typeof(object));
        typeof(IdempotencyKey).IsAssignableTo(typeof(Entity)).ShouldBeFalse();
    }
}
