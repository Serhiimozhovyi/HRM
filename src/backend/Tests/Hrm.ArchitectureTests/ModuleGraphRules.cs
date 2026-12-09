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
        ["AiTasks"] = ["Audit"],
        ["Audit"] = [],
        ["Settings"] = [],
        ["Org"] = [],
        ["Files"] = ["Audit"],
        ["Notifications"] = ["Recruiting", "Access", "AiTasks", "Onboarding"],
        // Recruiting → AiTasks: реалізує IAiTaskType і ставить задачі; → Audit: журнал доступу агента до ПД.
        ["Recruiting"] = ["Org", "Access", "Files", "Notifications", "AiTasks", "Audit"],
        // Candidate Portal → Recruiting (події, id заявки, контакти), Org (команда «майбутній працівник»), Files (документи),
        // Notifications (лист кандидату), Audit (журнал доступу).
        ["CandidatePortal"] = ["Recruiting", "Org", "Files", "Notifications", "Audit"],
        // Psychology → Org (картка працівника, пошук), Access (видача ролей психологам), Notifications (сигнали без змісту).
        // Ні Audit, ні Files, ні AiTasks, ні Calendar: власні журнали й жодних документів/агентів (ADR-0014).
        ["Psychology"] = ["Org", "Access", "Notifications"],
        // Onboarding → Recruiting (подія hired, довідник заявки), Org (посада, підрозділ), Access (ролі, власники), Files (документи задач),
        // CandidatePortal (порт IFutureEmployeeLookup, статус анкет), Audit (журнал доступу до відгуків).
        // Сповіщення — лише через події: Onboarding не посилається на Notifications.
        ["Onboarding"] = ["Recruiting", "Org", "Access", "Files", "CandidatePortal", "Audit"]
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

    [Fact]
    public void Ai_tasks_knows_nothing_about_domain_modules()
    {
        Actual()["AiTasks"].ShouldBe(["Audit"], "AI Tasks не залежить від доменних модулів: типи задач підключаються портом IAiTaskType");
    }

    [Fact]
    public void Candidate_portal_and_psychology_do_not_reference_ai_tasks()
    {
        // Психологія й анкети кандидата ніколи не потрапляють до агента (SDR-0001, ADR-0007).
        Actual()["CandidatePortal"].ShouldNotContain("AiTasks");
        Modules.All.Where(m => m.Name == "Psychology").ShouldAllBe(m => !Actual()[m.Name].Contains("AiTasks"));
    }

    [Fact]
    public void Onboarding_is_a_leaf_for_other_domain_modules()
    {
        var actual = Actual();
        actual["Recruiting"].ShouldNotContain("Onboarding");
        actual["CandidatePortal"].ShouldNotContain("Onboarding");
        actual["Org"].ShouldNotContain("Onboarding");
    }

    [Fact]
    public void Onboarding_reaches_notifications_and_ai_only_through_events()
    {
        var onboarding = Actual()["Onboarding"];
        onboarding.ShouldNotContain("Notifications");
        onboarding.ShouldNotContain("AiTasks");
    }
}
