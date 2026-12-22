using System.Security.Cryptography;
using System.Text;
using Hrm.Modules.Compensation.Domain;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Org.Contracts.Salary;
using Hrm.Platform.Domain;

namespace Hrm.Modules.Compensation.Application;

/// <summary>
/// Порт бюджету ФОП і зведених нарахувань: адаптери <c>file</c> (C&amp;B завантажує вивантаження 1С — шлях за замовчуванням і ручний резерв) і <c>stub</c>
/// (вигадані дані, лише Local, CI, Testing). Адаптер <c>onec</c> з'явиться з доступом до 1С. Той самий вибір, що в діапазонів: <c>Compensation:Adapter</c>.
/// </summary>
internal interface IPayrollSource
{
    string Name { get; }

    /// <summary>Джерело Org, у якому зіставляються підрозділи й посади.</summary>
    string Source { get; }

    Task<PayrollBatch> Fetch(CancellationToken ct);
}

internal sealed class FilePayrollSource(Stream file, string fileName, string source, DateOnly current) : IPayrollSource
{
    public string Name => CompAdapters.File;
    public string Source => source;

    public Task<PayrollBatch> Fetch(CancellationToken ct) => Task.FromResult(Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".xlsx" => PayrollFiles.ReadXlsx(file, current),
        ".json" => PayrollFiles.ReadJson(file, current),
        _ => throw new AppException(SalaryRangeFiles.BadFile, "Очікується файл .xlsx чи .json.", StatusCodes.Status400BadRequest)
    });
}

/// <summary>
/// Заглушка (лише Local, CI, Testing): вигадані бюджет і нарахування трьох останніх завершених місяців за штатом і зайнятістю Org. Детерміновано від id
/// підрозділу, посади й місяця, тож повторний запуск дає ті самі числа.
/// </summary>
internal sealed class StubPayrollSource(IConfiguration configuration, IMetricFacts org, ISalaryFacts salaries, IAbsenceFacts absences, CompSettings settings, TimeProvider time)
    : IPayrollSource
{
    public const int Months = 3;
    private const decimal DefaultSalary = 25_000m;

    public string Name => CompAdapters.Stub;
    public string Source => CompSourceSettings.Source(configuration);

    public async Task<PayrollBatch> Fetch(CancellationToken ct)
    {
        var plan = (await org.ListStaffingUnits(ct)).GroupBy(u => (u.DepartmentId, u.PositionId)).ToDictionary(g => g.Key, g => g.Sum(u => u.Rate));
        var today = Kyiv.Today(time);
        var current = Kyiv.MonthOf(today);
        var longDays = (await settings.Read(ct)).LongAbsenceDays;
        var rows = new List<PayrollRow>();
        for (var i = Months; i >= 1; i--)
        {
            var month = current.AddMonths(-i);
            // Довго відсутнім (декрет, служба) оклад не нараховується, як і в справжніх даних.
            var absent = await LongAbsent(month, today, longDays, ct);
            var actual = (await Salaries(Kyiv.EndOf(month), ct)).Where(s => !absent.Contains(s.EmploymentId)).ToLookup(s => (s.DepartmentId, s.PositionId));
            foreach (var key in plan.Keys.Union(actual.Select(a => a.Key)).OrderBy(k => k.DepartmentId).ThenBy(k => k.PositionId))
                rows.AddRange(StubPayroll.Rows(month, key.DepartmentId, key.PositionId, plan.GetValueOrDefault(key), [.. actual[key]], DefaultSalary));
        }
        return new PayrollBatch(rows, []);
    }

    private async Task<HashSet<Guid>> LongAbsent(DateOnly month, DateOnly today, int longDays, CancellationToken ct)
    {
        var absent = new HashSet<Guid>();
        Guid? after = null;
        do
        {
            var page = await absences.ListAbsenceDays(month, month, today, longDays, after, CompensationJobs.PageSize, ct);
            absent.UnionWith(page.Items.Where(a => a.LongAtMonthEnd).Select(a => a.EmploymentId));
            after = page.NextAfterEmploymentId;
        } while (after is not null);
        return absent;
    }

    private async Task<List<SalaryFact>> Salaries(DateOnly asOf, CancellationToken ct)
    {
        var all = new List<SalaryFact>();
        while (true)
        {
            var page = await salaries.List(asOf, all.Count == 0 ? null : all[^1].EmploymentId, CompensationJobs.PageSize, ct);
            all.AddRange(page);
            if (page.Count < CompensationJobs.PageSize) return all;
        }
    }
}

/// <summary>Вигадані рядки однієї пари «підрозділ, посада»: план за штатом, факт за зайнятістю з невеликими відхиленнями й премією не за планом.</summary>
internal static class StubPayroll
{
    public static IEnumerable<PayrollRow> Rows(DateOnly month, Guid department, Guid position, decimal rate, IReadOnlyList<SalaryFact> staff, decimal defaultSalary)
    {
        var known = staff.Where(s => s.SalaryFullRate is not null).ToList();
        var average = known.Count > 0 ? known.Average(s => s.SalaryFullRate!.Value) : defaultSalary;
        var noise = Noise(department, position, month);
        if (rate > 0)
        {
            var salary = rate * Hundreds(average);
            yield return Budget(PayrollArticles.Salary, salary, rate);
            yield return Budget(PayrollArticles.Bonus, salary * 0.10m, null);
            yield return Budget(PayrollArticles.Allowance, salary * 0.03m, null);
            yield return Budget(PayrollArticles.Vacation, salary * 0.06m, null);
        }
        var people = staff.Select(s => s.PersonId).Distinct().Count();
        if (people == 0) yield break;
        var paid = staff.Sum(s => s.Fte * (s.SalaryFullRate ?? defaultSalary));
        yield return Accrual(PayrollArticles.Salary, paid * (1m + (noise % 5 - 1) / 100m));
        yield return Accrual(PayrollArticles.Bonus, paid * (noise % 4 == 0 ? 0.22m : 0.08m + noise % 3 / 100m));
        yield return Accrual(PayrollArticles.Allowance, paid * (0.02m + noise % 4 / 100m));
        yield return Accrual(PayrollArticles.Vacation, paid * (0.04m + noise % 5 / 100m));

        PayrollRow Budget(string article, decimal amount, decimal? r) => Row(PayrollKinds.Budget, article, amount, r, null);
        PayrollRow Accrual(string article, decimal amount) => Row(PayrollKinds.Accrual, article, amount, null, people);
        PayrollRow Row(string kind, string article, decimal amount, decimal? r, int? n) =>
            new(kind, 0, month, "", null, article, Hundreds(amount), r, n) { DepartmentId = department, PositionId = position };
    }

    private static decimal Hundreds(decimal value) => Math.Round(value / 100m, 0, MidpointRounding.AwayFromZero) * 100m;

    private static int Noise(Guid department, Guid position, DateOnly month) =>
        SHA256.HashData(Encoding.UTF8.GetBytes($"{department:N}:{position:N}:{month:yyyyMM}"))[0];
}
