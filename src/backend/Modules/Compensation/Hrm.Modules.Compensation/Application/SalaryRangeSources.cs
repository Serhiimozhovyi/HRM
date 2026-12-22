using Hrm.Modules.Compensation.Domain;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Microsoft.Extensions.Hosting;

namespace Hrm.Modules.Compensation.Application;

/// <summary>
/// Порт джерела зарплатних діапазонів (ADR-0021): адаптери <c>file</c> (завантаження C&amp;B, усі середовища — шлях за замовчуванням і ручний резерв) і
/// <c>stub</c> (вигадані дані, лише Local, CI, Testing). Адаптер <c>onec</c> з'явиться з доступом до 1С. Внутрішній: у Contracts його немає.
/// </summary>
internal interface ISalaryRangeSource
{
    string Name { get; }

    /// <summary>Джерело Org, у якому зіставляються посади й підприємства.</summary>
    string Source { get; }

    Task<SalaryRangeBatch> Fetch(CancellationToken ct);
}

/// <summary>Адаптер <c>file</c>: файл C&amp;B <c>.xlsx</c> чи <c>.json</c> одного завантаження.</summary>
internal sealed class FileSalaryRangeSource(Stream file, string fileName, string source) : ISalaryRangeSource
{
    public string Name => CompAdapters.File;
    public string Source => source;

    public Task<SalaryRangeBatch> Fetch(CancellationToken ct) => Task.FromResult(Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".xlsx" => SalaryRangeFiles.ReadXlsx(file),
        ".json" => SalaryRangeFiles.ReadJson(file),
        _ => throw new AppException(SalaryRangeFiles.BadFile, "Очікується файл .xlsx чи .json.", StatusCodes.Status400BadRequest)
    });
}

/// <summary>Адаптер <c>stub</c> (лише Local, CI, Testing): загальний вигаданий діапазон для кожної посади джерела, детерміновано від ext_ref.</summary>
internal sealed class StubSalaryRangeSource(IConfiguration configuration, IEmployeeDirectory employees) : ISalaryRangeSource
{
    public string Name => CompAdapters.Stub;
    public string Source => CompSourceSettings.Source(configuration);

    public async Task<SalaryRangeBatch> Fetch(CancellationToken ct)
    {
        var positions = await employees.ListExtRefs(Source, OrgRefKinds.Position, ct);
        return new SalaryRangeBatch(StubSalaryRanges.Generate(positions.Select(p => p.ExtRef)), []);
    }
}

/// <summary>Конфігурація адаптера: <c>Compensation:Adapter</c> (<c>file</c>/<c>stub</c>), <c>Compensation:Source</c>, <c>Compensation:AllowStub</c>.</summary>
public static partial class CompSourceSettings
{
    [System.Text.RegularExpressions.GeneratedRegex("^[a-z0-9][a-z0-9:_-]{0,63}$")]
    private static partial System.Text.RegularExpressions.Regex SourcePattern();

    /// <summary>Джерело з запиту імпорту або типове; некоректне — 400 <c>comp_import_bad_source</c>.</summary>
    public static string Resolve(IConfiguration configuration, string? source)
    {
        source = string.IsNullOrWhiteSpace(source) ? Source(configuration) : source.Trim();
        return SourcePattern().IsMatch(source) ? source
            : throw new AppException(CompErrors.BadSource, "Джерело — код джерела оргструктури (латиниця, цифри, «:», «-», «_», до 64 символів).", StatusCodes.Status400BadRequest);
    }

    public const string DefaultSource = "file:org";

    public static string Adapter(IConfiguration configuration) => (configuration["Compensation:Adapter"] ?? "").Trim().ToLowerInvariant();

    public static string Source(IConfiguration configuration)
    {
        var value = configuration["Compensation:Source"]?.Trim();
        return string.IsNullOrEmpty(value) ? DefaultSource : value;
    }

    public static bool AllowStub(IConfiguration configuration) =>
        string.Equals(configuration["Compensation:AllowStub"]?.Trim(), "true", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Перевірка старту (Web, Worker, Migrator): заглушка діапазонів дозволена лише в Local, CI, Testing і з <c>Compensation:AllowStub=true</c>; <c>onec</c> поки
/// немає. Логіка та сама, що в перевірці адаптерів відсутностей і військового обліку: хост не стартує з такою конфігурацією.
/// </summary>
public sealed class CompensationAdapterStartupCheck(IConfiguration configuration, IHostEnvironment environment) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        CompAdapters.Validate(CompSourceSettings.Adapter(configuration), environment.EnvironmentName, CompSourceSettings.AllowStub(configuration));
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
