using System.Reflection;
using System.Text.Json.Nodes;
using Hrm.Modules.ManagerCabinet.Application;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Work;
using Shouldly;

namespace Hrm.ArchitectureTests;

/// <summary>
/// Кабінет керівника не віддає окладів, ФОП, РНОКПП, email, військового обліку й психологічних даних (SDR-0001, TDD «Безпека й персональні
/// дані»): ні в DTO контрактів огляду, ні у відповідях <c>/api/v1/manager/*</c> (рефлексія й схема OpenAPI).
/// </summary>
public class CabinetDataRules
{
    private static readonly string[] Forbidden =
        ["salary", "payroll", "fop", "taxid", "tax_id", "email", "military", "psych", "phone", "passport", "birth", "mail", "diagnosis", "reason"];

    private static bool IsForbidden(string name)
    {
        var lower = name.ToLowerInvariant();
        if (Forbidden.Any(lower.Contains)) return true;
        // «pay» лише як окреме слово PascalCase/camelCase (Pay, PayAmount), щоб не ловити «Display».
        var words = System.Text.RegularExpressions.Regex.Matches(name, "[A-Z]?[a-z]+|[A-Z]+(?![a-z])").Select(m => m.Value.ToLowerInvariant());
        return words.Any(w => w is "pay" or "wage" or "wages" or "pension");
    }

    private static IEnumerable<Type> OverviewContractTypes() =>
    [
        typeof(StaffingRow), typeof(DepartmentNode), typeof(EmployeeRow), typeof(EmployeePage), typeof(TenureStats), typeof(TurnoverStats),
        typeof(DataFreshness), typeof(VacancyStageCount), typeof(VacancyOverview), typeof(VacancyStats), typeof(NewcomerOverview), typeof(PendingAction),
        typeof(PresenceStats), typeof(AbsenceCalendar), typeof(TeamAbsenceRow), typeof(AbsenceInterval), typeof(OverlapPeriod), typeof(CurrentAbsence),
        typeof(AbsenceReturn), typeof(BalanceCount), typeof(EmploymentDeadline), typeof(AbsenceOverlapRule), typeof(AbsenceSyncResult), typeof(DepartmentStrain), typeof(OvertimeOverview),
        typeof(Hrm.Modules.Reports.Contracts.DepartmentTrends), typeof(Hrm.Modules.Development.Contracts.ReserveOverview)
    ];

    private static IEnumerable<Type> CabinetDtos() =>
        typeof(SummaryDto).Assembly.GetExportedTypes().Where(t => t.Namespace == typeof(SummaryDto).Namespace && t.Name.EndsWith("Dto", StringComparison.Ordinal));

    private static IEnumerable<(Type Type, string Property)> Properties(IEnumerable<Type> roots)
    {
        var seen = new HashSet<Type>();
        var queue = new Queue<Type>(roots);
        while (queue.Count > 0)
        {
            var type = queue.Dequeue();
            if (!seen.Add(type)) continue;
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                yield return (type, property.Name);
                foreach (var inner in Flatten(property.PropertyType))
                    if (inner.Namespace?.StartsWith("Hrm.", StringComparison.Ordinal) == true) queue.Enqueue(inner);
            }
        }
    }

    private static IEnumerable<Type> Flatten(Type type)
    {
        var inner = Nullable.GetUnderlyingType(type) ?? type;
        yield return inner;
        foreach (var argument in inner.IsGenericType ? inner.GetGenericArguments() : [])
            foreach (var nested in Flatten(argument)) yield return nested;
    }

    [Fact]
    public void Overview_contracts_and_cabinet_dtos_have_no_salary_pay_contact_military_or_psychology_fields()
    {
        var types = OverviewContractTypes().Concat(CabinetDtos()).ToList();
        CabinetDtos().ShouldNotBeEmpty();
        var offending = Properties(types).Where(p => IsForbidden(p.Property)).Select(p => $"{p.Type.Name}.{p.Property}").ToList();
        offending.ShouldBeEmpty();
    }

    [Fact]
    public void The_field_check_itself_catches_forbidden_names()
    {
        foreach (var name in new[] { "Salary", "MonthlyPay", "FopPlan", "TaxId", "WorkEmail", "MilitaryStatus", "PsychNote", "Diagnosis", "AbsenceReason", "BirthDate" })
            IsForbidden(name).ShouldBeTrue(name);
        foreach (var name in new[] { "Display", "FullName", "PositionName", "FilledFte", "Title" })
            IsForbidden(name).ShouldBeFalse(name);
    }

    [Fact]
    public void Openapi_schemas_of_manager_endpoints_have_no_forbidden_fields()
    {
        var file = FindOpenApi();
        var root = JsonNode.Parse(File.ReadAllText(file))!;
        var schemas = root["components"]!["schemas"]!.AsObject();
        var seen = new HashSet<string>();
        var properties = new List<string>();

        void Walk(JsonNode? node)
        {
            if (node is JsonObject obj)
            {
                if (obj["$ref"]?.GetValue<string>() is { } reference)
                {
                    var name = reference[(reference.LastIndexOf('/') + 1)..];
                    if (seen.Add(name)) Walk(schemas[name]);
                }
                if (obj["properties"] is JsonObject props)
                    foreach (var (key, value) in props)
                    {
                        properties.Add(key);
                        Walk(value);
                    }
                foreach (var (key, value) in obj)
                    if (key != "properties") Walk(value);
            }
            else if (node is JsonArray array)
                foreach (var item in array) Walk(item);
        }

        var paths = root["paths"]!.AsObject().Where(p => p.Key.StartsWith("/api/v1/manager/", StringComparison.Ordinal)).ToList();
        paths.Count.ShouldBe(11);
        foreach (var (_, item) in paths) Walk(item);
        properties.ShouldNotBeEmpty();
        properties.Where(IsForbidden).Distinct().ShouldBeEmpty();
    }

    [Fact]
    public void Openapi_has_real_manager_team_schema_not_a_same_named_dto_of_another_module()
    {
        var root = JsonNode.Parse(File.ReadAllText(FindOpenApi()))!;
        var schemas = root["components"]!["schemas"]!.AsObject();
        var props = schemas["ManagerTeamMemberDto"]!["properties"]!.AsObject().Select(p => p.Key).ToList();
        props.ShouldContain("fullName");
        props.ShouldContain("onAdaptation");
    }

    private static string FindOpenApi()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "openapi", "hrm.json");
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException("openapi/hrm.json не знайдено");
    }
}
