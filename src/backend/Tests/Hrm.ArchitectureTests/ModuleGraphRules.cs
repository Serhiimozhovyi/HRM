using Shouldly;

namespace Hrm.ArchitectureTests;

/// <summary>
/// Явний граф залежностей модулів (RFC, розділ 2, правило 1): ребро «A → B» — A посилається на Contracts модуля B.
/// Нове ребро додається в цей перелік тим самим PR, що й виклик.
/// </summary>
public class ModuleGraphRules
{
    /// <summary>Дозволені ребра. Notifications → Recruiting — реакція на події воронки (підписник), решта — виклики контрактів.</summary>
    private static readonly Dictionary<string, string[]> Allowed = new()
    {
        ["Access"] = ["Org"],
        ["Audit"] = [],
        ["Settings"] = [],
        ["Org"] = [],
        ["Files"] = ["Audit"],
        ["Notifications"] = ["Recruiting", "Access"],
        ["Recruiting"] = ["Org", "Access", "Files", "Notifications"],
        // Candidate Portal → Recruiting (події, id заявки, контакти), Org (команда «майбутній працівник»), Files (документи),
        // Notifications (лист кандидату), Audit (журнал доступу).
        ["CandidatePortal"] = ["Recruiting", "Org", "Files", "Notifications", "Audit"]
    };

    private static Dictionary<string, HashSet<string>> Actual() =>
        Modules.All.ToDictionary(
            m => m.Name,
            m => m.Implementation.GetReferencedAssemblies().Select(a => a.Name!)
                .Where(n => n.StartsWith("Hrm.Modules.", StringComparison.Ordinal) && n.EndsWith(".Contracts", StringComparison.Ordinal))
                .Select(n => n["Hrm.Modules.".Length..^".Contracts".Length])
                .Where(n => n != m.Name)
                .ToHashSet());

    [Fact]
    public void Module_dependencies_match_the_recorded_graph()
    {
        foreach (var (module, edges) in Actual())
            edges.Except(Allowed[module]).ShouldBeEmpty($"{module} має незаписане ребро графа: додайте його в ModuleGraphRules і в RFC");
    }

    [Fact]
    public void Recruiting_does_not_depend_on_candidate_portal()
    {
        // Статус анкети в карті найму Recruiting отримує через порт IQuestionnaireStatusSource, який реалізує Portal:
        // пряме ребро Recruiting → Portal дало б цикл із записаним ребром Portal → Recruiting.
        Actual()["Recruiting"].ShouldNotContain("CandidatePortal");
    }

    [Fact]
    public void Graph_has_no_cycles_except_the_recorded_recruiting_notifications_pair()
    {
        var edges = Actual();
        var cyclic = edges.SelectMany(e => e.Value.Where(to => edges[to].Contains(e.Key)).Select(to => string.Join("<->", new[] { e.Key, to }.Order())))
            .Distinct().ToList();
        cyclic.ShouldBe(["Notifications<->Recruiting"],
            "Цикл між модулями; Recruiting ↔ Notifications — відома реакція на події воронки");
    }
}
