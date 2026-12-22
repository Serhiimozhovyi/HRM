using System.Reflection;
using Hrm.Modules.Compensation;
using Hrm.Modules.Compensation.Application;
using Hrm.Modules.Compensation.Domain;
using Hrm.Platform.Domain;
using Hrm.Platform.Idempotency;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace Hrm.ArchitectureTests;

/// <summary>Правила модуля Compensation (ADR-0021, TDD hr-metrics-payroll, PR 2).</summary>
public class CompensationRules
{
    private static Assembly Compensation => typeof(CompensationModule).Assembly;

    [Fact]
    public void Salary_facts_of_org_are_used_only_by_compensation()
    {
        var contract = typeof(Hrm.Modules.Org.Contracts.Salary.ISalaryFacts);
        foreach (var module in Modules.All.Where(m => m.Name is not ("Org" or "Compensation")))
            foreach (var assembly in new[] { module.Implementation, module.Contracts })
                ReportsRules.ReferencedTypeNames(assembly).Where(t => t.Namespace == contract.Namespace)
                    .ShouldBeEmpty($"ISalaryFacts бере лише Compensation, а не {module.Name}");
        ReportsRules.ReferencedTypeNames(Compensation).Select(t => t.Name).ShouldContain(contract.Name);
    }

    [Fact]
    public void Compensation_knows_only_org_audit_and_ai_tasks()
    {
        var edges = Compensation.GetReferencedAssemblies().Select(a => a.Name!).Where(n => n.StartsWith("Hrm.Modules.", StringComparison.Ordinal)).Order().ToList();
        edges.ShouldBe(["Hrm.Modules.AiTasks.Contracts", "Hrm.Modules.Audit.Contracts", "Hrm.Modules.Compensation.Contracts", "Hrm.Modules.Org.Contracts"]);
        foreach (var module in Modules.All.Where(m => m.Name is not ("Compensation" or "Reports" or "HrAdmin" or "Development" or "Notifications")))
            module.Implementation.GetReferencedAssemblies().Select(a => a.Name!).ShouldNotContain("Hrm.Modules.Compensation.Contracts", module.Name);
    }

    [Fact]
    public void Reports_sees_compensation_only_through_signals_without_sums()
    {
        var contracts = typeof(Hrm.Modules.Compensation.Contracts.AssemblyMarker).Assembly;
        var used = ReportsRules.ReferencedTypeNames(typeof(Hrm.Modules.Reports.ReportsModule).Assembly)
            .Where(t => t.Namespace == "Hrm.Modules.Compensation.Contracts").Select(t => t.Name).Distinct().Order().ToList();
        // Ключі тоглів — константи (вбудовуються компілятором), тож у посиланнях їх може не бути.
        used.ShouldBeSubsetOf(["BelowRangeCount", "CompensationFeatureKeys", "ICompensationSignals", "PayrollOverBudget", "PayrollOverBudgetResult"]);
        used.ShouldContain("ICompensationSignals");
        // Контракти Compensation без сум: лише id, лічильники й коди.
        foreach (var type in contracts.GetExportedTypes())
            type.GetProperties().Where(p => p.PropertyType == typeof(decimal) || p.PropertyType == typeof(decimal?)).Select(p => $"{type.Name}.{p.Name}").ShouldBeEmpty();
        typeof(Hrm.Modules.Compensation.Contracts.BelowRangeCount).GetProperties().Select(p => p.Name).Order().ToList()
            .ShouldBe(["Count", "DepartmentId", "EnterpriseId"]);
        typeof(Hrm.Modules.Compensation.Contracts.PayrollOverBudget).GetProperties().Select(p => p.Name).Order().ToList()
            .ShouldBe(["DepartmentId", "EnterpriseId", "OverPermille"]);
    }

    [Fact]
    public void Hr_admin_sees_compensation_only_through_the_salary_check_codes()
    {
        // ADR-0033: лише перевірка нового окладу (коди), а не сигнали, джоби чи дозволи модуля.
        ReportsRules.ReferencedTypeNames(typeof(Hrm.Modules.HrAdmin.HrAdminModule).Assembly)
            .Where(t => t.Namespace == "Hrm.Modules.Compensation.Contracts").Select(t => t.Name).Distinct().Order().ToList()
            .ShouldBeSubsetOf(["ISalaryCheck", "SalaryBudgetPlaces", "SalaryCheckResult", "SalaryRangePlaces"]);
        typeof(Hrm.Modules.Compensation.Contracts.SalaryCheckResult).GetProperties().Select(p => p.Name).Order().ToList()
            .ShouldBe(["Budget", "BudgetMonth", "BudgetTestData", "Range"]);
    }

    [Fact]
    public void Development_and_notifications_touch_only_the_reward_contracts()
    {
        // ADR-0034: Development віддає курси й хвилини через порт, Notifications чує подію без сум.
        List<string> Used(Type module) => ReportsRules.ReferencedTypeNames(module.Assembly)
            .Where(t => t.Namespace == "Hrm.Modules.Compensation.Contracts").Select(t => t.Name).Distinct().Order().ToList();
        Used(typeof(Hrm.Modules.Development.DevelopmentModule)).ShouldBe(["ILearningYearSource", "LearningYear"]);
        Used(typeof(Hrm.Modules.Notifications.NotificationsModule)).ShouldBeSubsetOf(["CompensationFeatureKeys", "RewardStatementSent"]);
        typeof(Hrm.Modules.Compensation.Contracts.RewardStatementSent).GetProperties().Select(p => p.Name).Order().ToList().ShouldBe(["PersonId", "StatementId", "Version", "Year"]);
    }

    [Fact]
    public void Salary_amounts_are_sensitive_everywhere_and_never_printed()
    {
        var amounts = new (Type Type, string[] Properties)[]
        {
            (typeof(SalaryRange), ["Min", "Mid", "Max"]),
            (typeof(SalaryMonth), ["SalaryFullRate", "RangeMin"]),
            (typeof(SalaryRangeRow), ["Min", "Mid", "Max"]),
            (typeof(SalaryRangeDto), ["Min", "Mid", "Max"]),
            (typeof(SalaryStatsCellDto), ["Mean", "Median", "Min", "Max"]),
            (typeof(RewardStatement), ["MonthlySalary", "SalaryTotal", "Parts"]),
            (typeof(RewardLine), ["Name", "Amount"]),
            (typeof(RewardPartDto), ["Name", "Amount"]),
            (typeof(RewardFiguresDto), ["MonthlySalary", "SalaryTotal"]),
            (typeof(BelowSalaryRangeRowDto), ["FullName", "Salary", "RangeMin", "Difference"])
        };
        foreach (var (type, properties) in amounts)
            foreach (var name in properties)
                type.GetProperty(name)!.GetCustomAttribute<SensitiveAttribute>().ShouldNotBeNull($"{type.Name}.{name}");
        // Решта decimal-полів модуля — ставки й відсоток відхилення, не суми.
        string[] notSums = ["Fte", "PreviousFte", "FactFte", "Rate", "PlannedRate", "VacantRate", "DeviationPercent"];
        foreach (var type in Compensation.GetTypes().Where(t => t.Namespace?.StartsWith("Hrm.Modules.Compensation", StringComparison.Ordinal) == true))
            foreach (var p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                         .Where(p => (p.PropertyType == typeof(decimal) || p.PropertyType == typeof(decimal?)) && !notSums.Contains(p.Name)))
                p.GetCustomAttribute<SensitiveAttribute>().ShouldNotBeNull($"{type.Name}.{p.Name}: сума без [Sensitive]");
        new BelowSalaryRangeRowDto(Guid.Empty, Guid.Empty, "Вигаданий Тест", Guid.Empty, "Посада", Guid.Empty, "Відділ", 12345.67m, 15000m, 2654.33m)
            .ToString().ShouldNotContain("12345");
        new SalaryRangeRow(1, "P-1", null, null, new DateOnly(2026, 1, 1), 11111m, null, 22222m).ToString().ShouldNotContain("11111");

        new RewardRow(1, "T-1", 2026, RewardArticles.Bonus, "Премія", 98765m).ToString().ShouldNotContain("98765");
        new RewardPart(RewardArticles.Bonus, "Премія", 98765m).ToString().ShouldNotContain("98765");
        new RewardPartDto(RewardArticles.Bonus, "Премія", 98765m).ToString().ShouldNotContain("98765");

        // Записи ФОП із сумами: ToString не друкує сум.
        foreach (var type in Compensation.GetTypes().Where(t => t.Name.StartsWith("Payroll", StringComparison.Ordinal) && t.GetMethod("<Clone>$") is not null
                     && t.GetProperties().Any(p => p.PropertyType == typeof(decimal) || p.PropertyType == typeof(decimal?))))
            type.GetMethod("PrintMembers", BindingFlags.NonPublic | BindingFlags.Instance)!.GetCustomAttribute<System.Runtime.CompilerServices.CompilerGeneratedAttribute>()
                .ShouldBeNull($"{type.Name}: ToString друкує суми");
        // Висновок і аналіз пишуть про суми словами: у загальний журнал змін — лише замасковані.
        foreach (var name in new[] { nameof(PayrollReport.Figures), nameof(PayrollReport.Analysis), nameof(PayrollReport.Summary) })
            typeof(PayrollReport).GetProperty(name)!.GetCustomAttribute<SensitiveAttribute>().ShouldNotBeNull(name);

        // Внутрішній рядок статистики (SQL → клітинка): суми не друкуються.
        var statsRow = Compensation.GetType("Hrm.Modules.Compensation.Application.CompensationQueries+StatsRow", throwOnError: true)!;
        var row = Activator.CreateInstance(statsRow, "cell", 7, (decimal?)13579m, (decimal?)13579m, (decimal?)13579m, (decimal?)13579m, 1)!;
        row.ToString()!.ShouldNotContain("13579");

        // Контракти Org з окладом (знімок окладів Compensation, штатна одиниця): оклад — [Sensitive] і не друкується.
        var org = typeof(Hrm.Modules.Org.Contracts.Salary.ISalaryFacts).Assembly;
        var salaryProperties = org.GetTypes()
            .SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Select(p => (Type: t, Property: p)))
            .Where(x => (x.Property.PropertyType == typeof(decimal) || x.Property.PropertyType == typeof(decimal?))
                        && x.Property.Name.Contains("Salary", StringComparison.OrdinalIgnoreCase))
            .ToList();
        salaryProperties.Select(x => x.Type.Name).ShouldContain(nameof(Hrm.Modules.Org.Contracts.Salary.SalaryFact));
        foreach (var (type, property) in salaryProperties)
        {
            property.GetCustomAttribute<SensitiveAttribute>().ShouldNotBeNull($"{type.Name}.{property.Name}: оклад без [Sensitive]");
            // Записи: синтезований PrintMembers перевизначено (інакше ToString надрукує суму).
            if (type.GetMethod("<Clone>$") is not null)
                type.GetMethod("PrintMembers", BindingFlags.NonPublic | BindingFlags.Instance)!.GetCustomAttribute<System.Runtime.CompilerServices.CompilerGeneratedAttribute>()
                    .ShouldBeNull($"{type.Name}: ToString друкує оклад");
        }
        new Hrm.Modules.Org.Contracts.Salary.SalaryFact(Guid.Empty, Guid.Empty, Guid.Empty, Guid.Empty, Guid.Empty, 1m, 24680m).ToString().ShouldNotContain("24680");
        new Hrm.Modules.Org.Contracts.StaffingUnitInfo(Guid.Empty, Guid.Empty, "Відділ", "Посада", 24680m, 1m, null, null).ToString().ShouldNotContain("24680");
    }

    [Fact]
    public void Raw_delete_and_copy_sql_live_only_in_the_bulk_writer()
    {
        var writer = typeof(Hrm.Modules.Compensation.Infrastructure.CompensationDbContext).Assembly
            .GetType("Hrm.Modules.Compensation.Infrastructure.CompBulkWriter", throwOnError: true)!;
        foreach (var type in Compensation.GetTypes())
        {
            var top = type;
            while (top.DeclaringType is not null) top = top.DeclaringType;
            if (top == writer) continue;
            foreach (var s in ReportsRules.Literals(type))
            {
                var text = s.TrimStart().ToLowerInvariant();
                (text.StartsWith("delete ", StringComparison.Ordinal) || text.StartsWith("copy ", StringComparison.Ordinal) || text.Contains(" delete from ")
                 || text.StartsWith("update ", StringComparison.Ordinal))
                    .ShouldBeFalse($"{type.FullName}: сирий delete/update/COPY поза CompBulkWriter");
            }
        }
    }

    [Fact]
    public void Every_compensation_endpoint_requires_both_toggles_a_permission_and_the_import_is_a_file_without_idempotency()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => TestKeys.Apply(b));
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is { } t && t.StartsWith("/api/v1/compensation", StringComparison.Ordinal)).ToList();
        bool Payroll(RouteEndpoint e) => e.RoutePattern.RawText!.StartsWith("/api/v1/compensation/payroll", StringComparison.Ordinal);
        endpoints.Where(Payroll).Select(e => e.Metadata.GetMetadata<IEndpointNameMetadata>()!.EndpointName).Order().ToList()
            .ShouldBe(["analyzePayrollReport", "buildPayrollReport", "getPayrollControl", "getPayrollImportTemplate", "getPayrollReport", "importPayroll", "listPayrollImports",
                "listPayrollMonths", "listPayrollReports", "publishPayrollReport", "updatePayrollReportSummary"]);
        endpoints.Where(e => !Payroll(e)).Select(e => e.Metadata.GetMetadata<IEndpointNameMetadata>()!.EndpointName).Order().ToList()
            .ShouldBe(["getRewardImportTemplate", "getSalaryRangeImportTemplate", "getSalaryStats", "importRewards", "importSalaryRanges", "listBelowSalaryRange", "listMyRewards", "listRewardImports", "listRewards", "listSalaryRangeImports", "listSalaryRanges",
                "openMyReward", "previewReward", "searchRewards", "sendRewards"]);
        foreach (var e in endpoints)
        {
            var toggles = e.Metadata.GetOrderedMetadata<Hrm.Platform.Security.RequireFeatureMetadata>().Select(m => m.Key).ToList();
            toggles.ShouldContain("comp", e.DisplayName);
            toggles.ShouldContain(Payroll(e) ? "comp.payroll" : "comp.salary", e.DisplayName);
            // Збережена відповідь ключа ідемпотентності містила б суми.
            if (Payroll(e)) e.Metadata.GetMetadata<IdempotencyMetadata>().ShouldBeNull(e.DisplayName);
            var permission = e.Metadata.GetMetadata<Hrm.Platform.Security.RequirePermissionMetadata>()!.Permission;
            var rewards = e.RoutePattern.RawText!.Contains("/rewards", StringComparison.Ordinal);
            if (rewards)
            {
                toggles.ShouldContain("comp.rewards", e.DisplayName);
                e.Metadata.GetMetadata<IdempotencyMetadata>().ShouldBeNull(e.DisplayName);
            }
            // Власна винагорода — лише вхід і зв'язок з особою; решта — дозволи comp.*.
            if (e.RoutePattern.RawText!.StartsWith("/api/v1/compensation/me/rewards", StringComparison.Ordinal)) permission.ShouldBe("access.me.read", e.DisplayName);
            else if (e.RoutePattern.RawText!.Contains("/rewards/imports", StringComparison.Ordinal)) permission.ShouldBe("comp.import", e.DisplayName);
            else if (rewards) permission.ShouldBe("comp.salary.read", e.DisplayName);
            else permission.ShouldStartWith("comp.", Case.Sensitive, e.DisplayName);
        }
        // Імпорт — multipart: Idempotency-Key на файлових ендпоінтах заборонено (ADR-0019); повтор безпечний — повна заміна джерела, dryRun.
        var import = endpoints.Single(e => e.Metadata.GetMetadata<IEndpointNameMetadata>()!.EndpointName == "importSalaryRanges");
        import.Metadata.GetMetadata<IAcceptsMetadata>()!.ContentTypes.ShouldContain("multipart/form-data");
        import.Metadata.GetMetadata<IdempotencyMetadata>().ShouldBeNull();
    }

    [Fact]
    public void Compensation_ai_task_reads_only_stored_report_figures()
    {
        var task = Compensation.GetType("Hrm.Modules.Compensation.Application.PayrollAnalysisTaskType", throwOnError: true)!;
        task.GetConstructors().Single().GetParameters().Select(p => p.ParameterType.Name).ShouldBe(["CompensationDbContext", "CompAccess"]);
        // Тип задачі читає лише payroll_report: ні знімка окладів, ні діапазонів, ні рядків ФОП, ні працівників.
        var forbidden = new[] { "SalaryMonth", "SalaryRange", "PayrollLine", "ISalaryFacts", "IEmployeeDirectory", "PayrollStaff" };
        foreach (var type in Compensation.GetTypes().Where(t => t == task || t.DeclaringType == task))
            type.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .SelectMany(m => m.GetMethodBody()?.LocalVariables.Select(v => v.LocalType) ?? []).Concat(type.GetFields(BindingFlags.Instance | BindingFlags.NonPublic).Select(f => f.FieldType))
                .SelectMany(t => t.IsGenericType ? t.GetGenericArguments().Append(t) : [t]).Select(t => t.Name).Where(forbidden.Contains).ShouldBeEmpty(type.Name);
    }

    [Fact]
    public void Compensation_has_no_psychology_or_notification_types()
    {
        Compensation.GetReferencedAssemblies().Select(a => a.Name!).ShouldNotContain(n => n.Contains("Psychology") || n.Contains("Notifications"));
    }
}
