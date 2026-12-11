using Hrm.Modules.Compensation.Contracts;
using Hrm.Modules.Compensation.Domain;
using Hrm.Modules.Compensation.Infrastructure;
using Hrm.Modules.Org.Contracts.Salary;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.Compensation.Application;

/// <summary>
/// Нічні джоби Compensation. Знімок окладів (TDD «Знімок окладів»): відкриті місяці — поточний і попередній до дня закриття
/// (<c>platform.analytics-month-close-day</c>) — будуються з поточного Org; у день закриття попередній будується востаннє й заморожується (<c>closed</c>), далі
/// не перебудовується. Відповідність діапазону місяця рахується в транзакції його побудови, а далі вночі — набором для всіх збережених місяців (пізній
/// файл діапазонів з минулою датою). Ретенція працює й з вимкненими тоглами.
/// </summary>
internal sealed class CompensationJobs(
    CompensationDbContext db, CompBulkWriter writer, ISalaryFacts facts, CompSettings settings, IFeatureToggles toggles, SalaryRangeImporter importer,
    IServiceProvider services, IConfiguration configuration, IHostEnvironment environment, TimeProvider time, ILogger<CompensationJobs> log) : ICompensationJobs
{
    public const int PageSize = 2000;

    public async Task<int> RunSalarySnapshot(CancellationToken ct = default)
    {
        if (!await CompGate.IsOn(toggles, ct)) return 0;
        var config = await settings.Read(ct);
        var today = Kyiv.Today(time);
        var current = Kyiv.MonthOf(today);
        var previous = current.AddMonths(-1);
        var closed = (await db.SalaryMonths.AsNoTracking().Where(s => s.Month >= previous && s.Closed).Select(s => s.Month).Distinct().ToListAsync(ct)).ToHashSet();

        var written = 0;
        if (!closed.Contains(previous))
        {
            // Попередній місяць: до дня закриття — відкритий; у день закриття (чи пізніше, якщо ще не закрито) — остання побудова й заморожування.
            await Build(previous, Kyiv.EndOf(previous), close: today.Day >= config.CloseDay, ct);
            written++;
        }
        await Build(current, today, close: false, ct);
        written++;
        var changed = await writer.RecomputeRanges(null, ct);
        log.LogInformation("Знімок окладів: записано місяців {Months}, перераховано відповідність діапазону рядків {Changed}", written, changed);
        return written;
    }

    private async Task Build(DateOnly month, DateOnly asOf, bool close, CancellationToken ct)
    {
        var rows = new List<SalaryMonth>();
        var builtAt = time.GetUtcNow();
        Guid? after = null;
        while (true)
        {
            var page = await facts.List(asOf, after, PageSize, ct);
            rows.AddRange(page.Select(f => new SalaryMonth
            {
                Month = month, EmploymentId = f.EmploymentId, PersonId = f.PersonId, DepartmentId = f.DepartmentId, EnterpriseId = f.EnterpriseId,
                PositionId = f.PositionId, Fte = f.Fte, SalaryFullRate = f.SalaryFullRate, Closed = close, BuiltAt = builtAt
            }));
            if (page.Count < PageSize) break;
            after = page[^1].EmploymentId;
        }
        await writer.ReplaceMonth(month, rows, ct);
    }

    public async Task<int> RunRetention(CancellationToken ct = default)
    {
        var config = await settings.Read(ct);
        var current = Kyiv.MonthOf(Kyiv.Today(time));
        var before = current.AddMonths(-(config.RetentionMonths - 1));
        var months = await writer.PurgeMonthsBefore(before, ct);

        // Замінені діапазони — ще строк ретенції після заміни; журнал імпортів — 365 днів. Через EF: видалення потрапляють у журнал змін.
        var now = time.GetUtcNow();
        var rangeEdge = now.AddMonths(-config.RetentionMonths);
        var ranges = await db.Ranges.Where(r => r.ReplacedAt != null && r.ReplacedAt < rangeEdge).ToListAsync(ct);
        var importEdge = now.AddDays(-CompSettingKeys.ImportRetentionDays);
        var imports = await db.Imports.Where(i => i.StartedAt < importEdge).ToListAsync(ct);
        foreach (var chunk in ranges.Chunk(500)) { db.Ranges.RemoveRange(chunk); await db.SaveChangesAsync(ct); }
        foreach (var chunk in imports.Chunk(500)) { db.Imports.RemoveRange(chunk); await db.SaveChangesAsync(ct); }
        var total = months + ranges.Count + imports.Count;
        if (total > 0) log.LogInformation("Compensation: ретенція — місяців {Months}, діапазонів {Ranges}, імпортів {Imports}", months, ranges.Count, imports.Count);
        return total;
    }

    public async Task<int> LoadStubRanges(CancellationToken ct = default)
    {
        // Migrator не запускає hosted-сервісів (CompensationAdapterStartupCheck), тож та сама перевірка — тут: заглушка поза Local, CI, Testing чи без
        // Compensation:AllowStub=true — виняток, вигадані діапазони не потрапляють у робоче середовище.
        CompAdapters.Validate(CompSourceSettings.Adapter(configuration), environment.EnvironmentName, CompSourceSettings.AllowStub(configuration));
        if (services.GetService<ISalaryRangeSource>() is not { Name: CompAdapters.Stub } stub) return 0;
        // Повторний запуск сідера нічого не змінює: діапазони заглушки вже є.
        if (await db.Ranges.AsNoTracking().AnyAsync(r => r.Source == stub.Source && r.ReplacedAt == null, ct)) return 0;
        var report = await importer.Apply(stub, new SalaryRangeApplyOptions(DryRun: false, ConfirmDeletes: true, ByUserId: null), ct);
        return report.Inserted;
    }
}

/// <summary>
/// Сигнали для алертів Reports: лише кількість окладів нижче мінімуму за підрозділом, без сум і осіб. Місяця ще немає в знімку (новий місяць до нічної
/// побудови, тогли вимкнено) — null, «даних немає», а не «нікого нижче діапазону»: алерти не закриваються. Рядки місяця з'являються лише разом з
/// відповідністю діапазону (одна транзакція побудови), тож наявні рядки — завершена побудова.
/// </summary>
internal sealed class CompensationSignals(CompensationDbContext db, IFeatureToggles toggles) : ICompensationSignals
{
    public async Task<IReadOnlyList<BelowRangeCount>?> BelowRangeCounts(DateOnly month, CancellationToken ct = default)
    {
        if (!await CompGate.IsOn(toggles, ct)) return null;
        if (!await db.SalaryMonths.AsNoTracking().AnyAsync(s => s.Month == month, ct)) return null;
        return await db.SalaryMonths.AsNoTracking().Where(s => s.Month == month && s.BelowRange)
            .GroupBy(s => new { s.DepartmentId, s.EnterpriseId })
            .Select(g => new BelowRangeCount(g.Key.DepartmentId, g.Key.EnterpriseId, g.Count()))
            .ToListAsync(ct);
    }
}
