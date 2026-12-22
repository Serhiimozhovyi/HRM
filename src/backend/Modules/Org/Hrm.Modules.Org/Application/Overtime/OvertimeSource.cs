using Hrm.Modules.Org.Application.Absences;
using Hrm.Modules.Org.Domain;
using Hrm.Modules.Org.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace Hrm.Modules.Org.Application.Overtime;

/// <summary>Порт табеля (ADR-0011): ручний адаптер — файл, <c>stub</c> — вигадані дані для Local і CI. Адаптера 1С ще немає (Q-325).</summary>
internal interface IOvertimeSource
{
    string Name { get; }

    /// <summary>Джерело трудових відносин Org, до яких належать рядки.</summary>
    string Source { get; }

    Task<IReadOnlyList<OvertimeRow>> Fetch(DateOnly fromMonth, DateOnly toMonth, CancellationToken ct);
}

public static class OvertimeAdapters
{
    public const string Stub = "stub";

    /// <summary>Заглушка — лише Local/CI/Testing і з <c>Org:Overtime:AllowStub=true</c>; іншого адаптера немає.</summary>
    public static void Validate(string? adapter, string environment, bool allowStub)
    {
        if (string.IsNullOrWhiteSpace(adapter)) return;
        if (!string.Equals(adapter.Trim(), Stub, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Org:Overtime:Adapter: невідомий адаптер «{adapter}» (є лише stub; табель завантажують файлом).");
        if (!AbsenceAdapters.StubAllowed(environment, allowStub))
            throw new InvalidOperationException(
                $"Org:Overtime:Adapter=stub дозволений лише в середовищах {string.Join(", ", AbsenceAdapters.StubEnvironments)} і з Org:Overtime:AllowStub=true, а не в «{environment}».");
    }

    public static void Validate(IConfiguration configuration, string environment) => Validate(configuration["Org:Overtime:Adapter"], environment,
        string.Equals(configuration["Org:Overtime:AllowStub"]?.Trim(), "true", StringComparison.OrdinalIgnoreCase));
}

/// <summary>Перевірка старту: вигаданий табель не може потрапити на PredProd чи Prod.</summary>
public sealed class OvertimeAdapterStartupCheck(IConfiguration configuration, IHostEnvironment environment) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        OvertimeAdapters.Validate(configuration, environment.EnvironmentName);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Вигаданий табель: у чверті працівників понаднормові є щомісяця (12–39 год), в інших — нуль. Однаковий між запусками.</summary>
internal sealed class StubOvertimeSource(OrgDbContext db, string source) : IOvertimeSource
{
    public string Name => OvertimeAdapters.Stub;
    public string Source => source;

    public async Task<IReadOnlyList<OvertimeRow>> Fetch(DateOnly fromMonth, DateOnly toMonth, CancellationToken ct)
    {
        var staff = await db.Employments.AsNoTracking().Where(e => e.Source == source).OrderBy(e => e.ExtRef).Select(e => new { e.ExtRef, e.StartDate, e.EndDate }).ToListAsync(ct);
        var rows = new List<OvertimeRow>();
        for (var m = fromMonth; m <= toMonth; m = m.AddMonths(1))
            foreach (var e in staff.Where(e => e.StartDate < m.AddMonths(1) && (e.EndDate is null || e.EndDate >= m)))
            {
                var h = StubAbsenceData.Hash(e.ExtRef);
                rows.Add(new OvertimeRow(rows.Count + 1, e.ExtRef, m, h % 4 == 0 ? 12 + StubAbsenceData.Hash($"{e.ExtRef}-{m:yyyyMM}") % 28 : 0));
            }
        return rows;
    }
}
