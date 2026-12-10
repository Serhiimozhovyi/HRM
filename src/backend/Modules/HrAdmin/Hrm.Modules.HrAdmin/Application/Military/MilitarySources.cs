using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Features;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.HrAdmin.Application;

/// <summary>Заглушка джерела (лише Local, CI, Testing): вигадані записи для осіб джерела Org, детерміновано від <c>ext_ref</c>.</summary>
internal sealed class StubMilitarySource(IConfiguration configuration, IEmployeeDirectory people, IEmploymentFacts facts, TimeProvider time) : IMilitarySource
{
    public string Name => MilitaryAdapters.Stub;

    public string Source => MilitarySourceSettings.Source(configuration);

    public async Task<MilitaryBatch> Fetch(CancellationToken ct)
    {
        var today = Kyiv.Today(time);
        var refs = new List<PersonRefWithId>();
        Guid? after = null;
        while (true)
        {
            var page = await people.ListPersonRefs(Source, after, 500, ct);
            refs.AddRange(page);
            if (page.Count < 500) break;
            after = page[^1].PersonId;
        }
        var placements = new Dictionary<Guid, PersonPlacement>();
        foreach (var chunk in refs.Chunk(500))
            foreach (var p in await facts.GetPlacements(chunk.Select(r => r.PersonId).ToList(), today, ct)) placements[p.PersonId] = p;
        var stub = refs.Select(r =>
        {
            placements.TryGetValue(r.PersonId, out var p);
            return new StubPerson(r.ExtRef, p?.Active == true, p?.ActiveSince);
        }).ToList();
        return StubMilitaryData.Generate(stub, today);
    }
}

public static class MilitarySourceSettings
{
    public const string DefaultSource = "file:org";

    public static string Source(IConfiguration configuration)
    {
        var value = configuration["HrAdmin:Military:Source"]?.Trim();
        return string.IsNullOrEmpty(value) ? DefaultSource : value;
    }

    public static string Adapter(IConfiguration configuration) => (configuration["HrAdmin:Military:Adapter"] ?? "").Trim().ToLowerInvariant();
}

/// <summary>
/// Перевірка старту (Web і Worker): заглушка військового обліку дозволена лише в Local/CI/Testing і з <c>HrAdmin:Military:AllowStub=true</c>;
/// <c>onec</c> поки не реалізовано. Логіка та сама, що в перевірці адаптера відсутностей Org: хост не стартує з такою конфігурацією.
/// </summary>
public sealed class MilitaryAdapterStartupCheck(
    IConfiguration configuration, IHostEnvironment environment, IServiceProvider services, ILogger<MilitaryAdapterStartupCheck>? logger = null) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var adapter = MilitarySourceSettings.Adapter(configuration);
        var syncEnabled = false;
        if (adapter == MilitaryAdapters.OneC)
        {
            try
            {
                await using var scope = services.CreateAsyncScope();
                syncEnabled = await scope.ServiceProvider.GetRequiredService<IFeatureToggles>().IsEnabled(Contracts.HrControlFeatureKeys.MilitarySync, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger?.LogError("Не вдалося прочитати тогол {Toggle} під час старту ({ErrorType}): перевірку адаптера військового обліку «onec» відкладено до запуску джоби",
                    Contracts.HrControlFeatureKeys.MilitarySync, ex.GetType().Name);
                return;
            }
        }
        MilitaryAdapters.Validate(adapter, environment.EnvironmentName, syncEnabled, MilitaryAdapters.AllowStubFlag(configuration));
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
