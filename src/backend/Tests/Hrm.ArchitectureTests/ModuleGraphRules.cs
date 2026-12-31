extern alias workerhost;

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
        // Notifications → HrAdmin: підписка на події запитів керівника до HR й IHrRequestNoticeDirectory.
        // Notifications → Compensation (ADR-0034): лише подія compensation.reward-sent.
        // Notifications → Reports (PR 2 HR-метрик): події reports.alert-* і IMetricAlertDirectory (тексти без ПІБ і сум, дозвіл адресатів).
        // Notifications → Org, Audit (ADR-0042): коди Telegram людям без облікового запису — пошук, місце роботи в області, журнал доступу.
        ["Notifications"] = ["Recruiting", "Access", "AiTasks", "Onboarding", "HrAdmin", "Development", "Veterans", "Reports", "Compensation", "Engagement", "Org", "Audit"],
        // Recruiting → AiTasks: реалізує IAiTaskType і ставить задачі; → Audit: журнал доступу агента до ПД.
        // → Processes (ADR-0016): кроки погодження оферу (IProcessEngine, IManualApprovals).
        ["Recruiting"] = ["Org", "Access", "Files", "Notifications", "AiTasks", "Audit", "Processes"],
        // Candidate Portal → Recruiting (події, id заявки, контакти), Org (команда «майбутній працівник»), Files (документи),
        // Notifications (лист кандидату), Audit (журнал доступу).
        ["CandidatePortal"] = ["Recruiting", "Org", "Files", "Notifications", "Audit"],
        // Psychology → Org (картка працівника, пошук), Access (видача ролей психологам), Notifications (сигнали без змісту).
        // Ні Audit, ні AiTasks, ні Calendar: власні журнали й жодних агентів (ADR-0014).
        // → Recruiting (ADR-0024, зріз 2): лише Contracts — черга кандидатів psych_check (IPsychCheckDirectory); на Psychology не посилається ніхто.
        // → Files (ADR-0035, proposed): лише файли бібліотеки матеріалів (загальний зміст без персональних даних), тогл psych.materials.
        ["Psychology"] = ["Org", "Access", "Notifications", "Recruiting", "Files"],
        // Onboarding → Recruiting (подія hired, довідник заявки), Org (посада, підрозділ), Access (ролі, власники), Files (документи задач),
        // CandidatePortal (порт IFutureEmployeeLookup, статус анкет), Audit (журнал доступу до відгуків).
        // Сповіщення — лише через події: Onboarding не посилається на Notifications.
        // → HrAdmin: подія hr-requests.dismissal-approved (справа звільнення за погодженим запитом) і IHrRequestNoticeDirectory (номер запиту).
        ["Onboarding"] = ["Recruiting", "Org", "Access", "Files", "CandidatePortal", "Audit", "HrAdmin"],
        // Manager Cabinet → Org, Recruiting, Onboarding (читання через IOrgOverview, IRecruitingOverview, IOnboardingOverview), Access (імена
        // користувачів), Audit (журнал доступу до календаря відсутностей, зріз 2). Вхідні дії — платформний порт IPendingActionSource, ребер
        // не додає. Лист графа: на нього ніхто не посилається.
        // → Reports: лише IDepartmentTrendReader (динаміка укомплектованості й плинності для HR-ризиків, БВ-7).
        ["ManagerCabinet"] = ["Org", "Recruiting", "Onboarding", "Access", "Audit", "Development", "Reports"],
        // Development (ADR-0018) → Org (місця роботи, працівники, контакти), Access (користувачі, власники черги), Audit (журнал доступу),
        // HrAdmin (подія training-approved і IHrTrainingRequests). Сповіщення — лише через події: на Notifications не посилається.
        // → Compensation (ADR-0034): лише порт ILearningYearSource (курси й хвилини за рік).
        ["Development"] = ["Org", "Access", "Audit", "HrAdmin", "Compensation"],
        // Veterans (SDR-0001) → Org (особа, підрозділ, звірка зайнятості), Access (користувачі, координатори), Audit (журнал доступу до ПІБ і карток).
        // Сповіщення — лише через події й IVeteranNoticeDirectory: на Notifications не посилається; Psychology, ManagerCabinet, Recruiting про нього не знають.
        // → HrAdmin (ADR-0020): лише IMilitaryServiceFeed (стрічка статусу служби), перевіряє Veterans_uses_only_the_military_service_feed_of_hr_admin.
        // → AiTasks (PR 3): реалізує IAiTaskType veterans.monitoring і ставить задачу; вхід без ПД (Veterans_monitoring_task_reads_no_candidate_data).
        ["Veterans"] = ["Org", "Access", "Audit", "HrAdmin", "AiTasks"],
        // Processes — порт процесів (ADR-0016): не знає доменних модулів, лише Platform. Власники процесів посилаються на його Contracts.
        ["Processes"] = [],
        // HR Admin → Org (працівник, підрозділ, посада), Access (користувачі, кандидати на рішення), Files (вкладення), Processes (IProcessEngine),
        // Audit (журнал доступу). Onboarding і Notifications підписуються на його події: HR Admin про них не знає.
        // → Compensation (ADR-0033): лише ISalaryCheck — коди перевірки нового окладу, без сум.
        ["HrAdmin"] = ["Org", "Access", "Files", "Processes", "Audit", "Compensation"],
        // Reports (ADR-0022, TDD hr-metrics-payroll): факти лише через Contracts — IMetricFacts/IAbsenceFacts (Org), IExitFacts (Onboarding),
        // IVacancyFacts (Recruiting), IMilitaryAggregates (HR Admin), журнал доступу (Audit); Access — адресати алертів (PR 2).
        // → Compensation (PR 2): лише ICompensationSignals (лічильники окладів нижче діапазону й відсоток перевищення ФОП, без сум) — Compensation_is_seen_by_reports_only_through_signals.
        ["Reports"] = ["Org", "Access", "Audit", "Onboarding", "Recruiting", "HrAdmin", "Compensation"],
        // Compensation (ADR-0021) → Org (ISalaryFacts — лише тут, довідники, ПІБ для списку «нижче діапазону»), Audit (журнал доступу), AiTasks (аналіз місячного
        // звіту ФОП: лише агреговані суми груп від порогу; оклади агентам не йдуть). Сповіщень немає; на нього посилаються Reports (сигнали) HR Admin (перевірка нового окладу, ADR-0035), Development (порт навчання) і Notifications (подія), ADR-0034.
        ["Compensation"] = ["Org", "Audit", "AiTasks"],
        // Engagement (ADR-0040) → Org (підрозділи, місця роботи, посади), Access (скільки учасників опитування мають обліковий запис). Сповіщення — лише подіями;
        // посилається на нього тільки Notifications (події й ISurveyAudience).
        ["Engagement"] = ["Org", "Access"]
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

    [Fact]
    public void Manager_cabinet_edges_are_exactly_org_recruiting_onboarding_access_audit()
    {
        Actual()["ManagerCabinet"].Order().ToList().ShouldBe(["Access", "Audit", "Development", "Onboarding", "Org", "Recruiting", "Reports"]);
    }

    [Fact]
    public void Absence_source_port_is_internal_to_org_and_cabinet_sees_neither_the_stub_nor_org_infrastructure()
    {
        // Порт IAbsenceSource і заглушка — внутрішні для Org: у Contracts їх немає, Cabinet не посилається на збірку Org.
        var org = Modules.All.Single(m => m.Name == "Org");
        org.Contracts.GetExportedTypes().Select(t => t.Name).ShouldNotContain("IAbsenceSource");
        org.Contracts.GetTypes().Select(t => t.Name).ShouldNotContain("StubAbsenceSource");
        var port = org.Implementation.GetTypes().Single(t => t.Name == "IAbsenceSource");
        port.IsPublic.ShouldBeFalse();
        org.Implementation.GetTypes().Single(t => t.Name == "StubAbsenceSource").IsPublic.ShouldBeFalse();

        var cabinet = Modules.All.Single(m => m.Name == "ManagerCabinet").Implementation;
        cabinet.GetReferencedAssemblies().Select(a => a.Name).ShouldNotContain("Hrm.Modules.Org");
        cabinet.GetTypes().Select(t => t.Name).ShouldNotContain("StubAbsenceSource");
    }

    [Fact]
    public void Nothing_depends_on_manager_cabinet()
    {
        // Кабінет — лист графа: ні реалізації, ні Contracts модулів на нього не посилаються (інакше з'явиться цикл).
        foreach (var module in Modules.All.Where(m => m.Name != "ManagerCabinet"))
        {
            Actual()[module.Name].ShouldNotContain("ManagerCabinet");
            module.Contracts.GetReferencedAssemblies().Select(a => a.Name!).Where(n => n.StartsWith("Hrm.Modules.ManagerCabinet", StringComparison.Ordinal))
                .ShouldBeEmpty($"Contracts {module.Name} посилаються на ManagerCabinet");
        }
        typeof(Hrm.Platform.Domain.Entity).Assembly.GetReferencedAssemblies().Select(a => a.Name!)
            .ShouldNotContain(n => n.StartsWith("Hrm.Modules.ManagerCabinet", StringComparison.Ordinal));
    }

    [Fact]
    public void Manager_cabinet_does_not_reference_psychology_ai_tasks_files_or_candidate_portal()
    {
        var cabinet = Modules.All.Single(m => m.Name == "ManagerCabinet");
        var referenced = cabinet.Implementation.GetReferencedAssemblies().Concat(cabinet.Contracts.GetReferencedAssemblies()).Select(a => a.Name!).ToList();
        foreach (var forbidden in new[] { "Psychology", "AiTasks", "Files", "CandidatePortal" })
            referenced.Where(n => n.StartsWith($"Hrm.Modules.{forbidden}", StringComparison.Ordinal))
                .ShouldBeEmpty($"ManagerCabinet посилається на {forbidden}");
    }

    [Fact]
    public void Manager_cabinet_assembly_has_no_psychology_types_or_strings()
    {
        // Кабінет не має підключення HrmPsych і не згадує психологію ні в типах, ні в рядкових літералах збірки.
        var assembly = Modules.All.Single(m => m.Name == "ManagerCabinet").Implementation;
        assembly.GetTypes().Select(t => t.FullName!).Where(n => n.Contains("psych", StringComparison.OrdinalIgnoreCase)).ShouldBeEmpty();

        using var stream = File.OpenRead(assembly.Location);
        using var pe = new System.Reflection.PortableExecutable.PEReader(stream);
        var reader = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
        var strings = new List<string>();
        var handle = System.Reflection.Metadata.Ecma335.MetadataTokens.UserStringHandle(1);
        while (!handle.IsNil)
        {
            strings.Add(reader.GetUserString(handle));
            handle = System.Reflection.Metadata.Ecma335.MetadataReaderExtensions.GetNextHandle(reader, handle);
        }
        strings.ShouldNotBeEmpty();
        strings.Where(s => s.Contains("psych", StringComparison.OrdinalIgnoreCase) || s.Contains("HrmPsych", StringComparison.OrdinalIgnoreCase))
            .ShouldBeEmpty("рядки з psych у збірці кабінету");
    }

    [Fact]
    public void Psychology_does_not_implement_the_pending_action_port()
    {
        // Вхідні дії — не для психолога: порт реалізують модулі, де є черга дій (список нижче).
        var psychology = Modules.All.Single(m => m.Name == "Psychology").Implementation;
        psychology.GetTypes().Where(t => typeof(Hrm.Platform.Work.IPendingActionSource).IsAssignableFrom(t)).ShouldBeEmpty();
        var implementors = Modules.All.Select(m => (m.Name, Types: m.Implementation.GetTypes().Where(t => !t.IsAbstract && typeof(Hrm.Platform.Work.IPendingActionSource).IsAssignableFrom(t))))
            .Where(x => x.Types.Any()).Select(x => x.Name).Order().ToList();
        implementors.ShouldBe(["CandidatePortal", "Development", "HrAdmin", "Onboarding", "Processes", "Recruiting", "Reports", "Veterans"]);
    }

    [Fact]
    public void Processes_knows_no_other_module_and_hr_admin_is_a_leaf_for_event_subscribers()
    {
        var actual = Actual();
        actual["Processes"].ShouldBeEmpty("Processes — порт: доменних модулів не знає (ADR-0016)");
        foreach (var module in Modules.All.Where(m => m.Name != "HrAdmin" && m.Name is not ("Onboarding" or "Notifications" or "Development" or "Veterans" or "Reports")))
            actual[module.Name].ShouldNotContain("HrAdmin", $"{module.Name} не має залежати від HR Admin");
        var hrAdmin = actual["HrAdmin"];
        foreach (var forbidden in new[] { "Onboarding", "ManagerCabinet", "Notifications", "Psychology", "AiTasks", "CandidatePortal", "Recruiting", "Development" })
            hrAdmin.ShouldNotContain(forbidden, $"HrAdmin посилається на {forbidden}");
        hrAdmin.Order().ToList().ShouldBe(["Access", "Audit", "Compensation", "Files", "Org", "Processes"]);
    }

    [Fact]
    public void Hr_admin_and_processes_assemblies_have_no_psychology_types_or_strings()
    {
        foreach (var name in new[] { "HrAdmin", "Processes" })
        {
            var assembly = Modules.All.Single(m => m.Name == name).Implementation;
            assembly.GetTypes().Select(t => t.FullName!).Where(n => n.Contains("psych", StringComparison.OrdinalIgnoreCase)).ShouldBeEmpty();
            UserStrings(assembly).Where(s => s.Contains("psych", StringComparison.OrdinalIgnoreCase)).ShouldBeEmpty($"рядки з psych у збірці {name}");
        }
    }

    [Fact]
    public void Hr_admin_and_processes_events_carry_only_ids_codes_and_dates()
    {
        // Події без довільних рядків: лише коди (вид, результат, рушій, дозвіл), id й дати; тексти й суми в подіях заборонені (SDR-0001).
        var allowedStringNames = new HashSet<string> { "TypeCode", "Outcome", "Engine", "DecidePermission", "ProcessKey", "SourceModule", "Area", "Kind", "Step", "SourceRef", "Code", "Status" };
        foreach (var name in new[] { "HrAdmin", "Processes" })
        {
            var events = Modules.All.Single(m => m.Name == name).Contracts.GetExportedTypes()
                .Where(t => t.GetCustomAttributes(typeof(Hrm.Platform.Messaging.IntegrationEventAttribute), false).Length > 0).ToList();
            events.ShouldNotBeEmpty();
            foreach (var e in events)
                e.GetProperties().Where(p => p.PropertyType == typeof(string) && !allowedStringNames.Contains(p.Name)).Select(p => $"{e.Name}.{p.Name}").ShouldBeEmpty();
        }
    }

    [Fact]
    public void Hr_admin_event_names_are_stable()
    {
        var names = Modules.All.Single(m => m.Name == "HrAdmin").Contracts.GetExportedTypes()
            .SelectMany(t => t.GetCustomAttributes(typeof(Hrm.Platform.Messaging.IntegrationEventAttribute), false).Cast<Hrm.Platform.Messaging.IntegrationEventAttribute>())
            .Select(a => a.Name).Order().ToList();
        names.ShouldBe(["hr-control.personal-data-reminder", "hr-control.purged", "hr-control.task-opened", "hr-deadlines.step-reached", "hr-events.access-change-opened", "hr-events.closed", "hr-events.mismatch", "hr-events.opened", "hr-events.order-registered", "hr-events.order-signed", "hr-events.purged", "hr-events.step-overdue", "hr-military.event", "hr-requests.cancelled", "hr-requests.claimed", "hr-requests.comment-added", "hr-requests.decided", "hr-requests.dismissal-approved",
            "hr-requests.done", "hr-requests.overdue", "hr-requests.purged", "hr-requests.submitted", "hr-requests.training-approved"]);
        Modules.All.Single(m => m.Name == "Processes").Contracts.GetExportedTypes()
            .SelectMany(t => t.GetCustomAttributes(typeof(Hrm.Platform.Messaging.IntegrationEventAttribute), false).Cast<Hrm.Platform.Messaging.IntegrationEventAttribute>())
            .Select(a => a.Name).ShouldBe(["processes.completed"]);
    }

    [Fact]
    public void Hr_admin_free_text_fields_are_marked_sensitive()
    {
        var sensitive = typeof(Hrm.Platform.Domain.SensitiveAttribute);
        var domain = Modules.All.Single(m => m.Name == "HrAdmin").Implementation.GetTypes().Where(t => t.Namespace == "Hrm.Modules.HrAdmin.Domain" && t.IsClass).ToList();
        foreach (var (type, property) in new[]
                 {
                     ("HrRequest", "Payload"), ("HrRequest", "SubjectName"), ("HrRequest", "DecisionComment"), ("HrRequest", "DoneNote"),
                     ("HrRequest", "CancelReason"), ("HrRequestComment", "Body")
                 })
            domain.Single(t => t.Name == type).GetProperty(property)!.GetCustomAttributes(sensitive, false).ShouldNotBeEmpty($"{type}.{property} має бути [Sensitive]");
        typeof(Hrm.Modules.Processes.Domain.ProcessRun).GetProperty("DecisionComment")!.GetCustomAttributes(sensitive, false).ShouldNotBeEmpty();
    }

    private static IReadOnlyList<string> UserStrings(System.Reflection.Assembly assembly)
    {
        using var stream = File.OpenRead(assembly.Location);
        using var pe = new System.Reflection.PortableExecutable.PEReader(stream);
        var reader = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
        var strings = new List<string>();
        var handle = System.Reflection.Metadata.Ecma335.MetadataTokens.UserStringHandle(1);
        while (!handle.IsNil)
        {
            strings.Add(reader.GetUserString(handle));
            handle = System.Reflection.Metadata.Ecma335.MetadataReaderExtensions.GetNextHandle(reader, handle);
        }
        return strings;
    }

    [Fact]
    public void Onboarding_assembly_has_no_psychology_types_or_strings()
    {
        // Звільнення живе в Onboarding, але психології не знає: ні типів, ні рядків (малі групи — у Platform, а не через Psychology).
        var assembly = Modules.All.Single(m => m.Name == "Onboarding").Implementation;
        assembly.GetTypes().Select(t => t.FullName!).Where(n => n.Contains("psych", StringComparison.OrdinalIgnoreCase)).ShouldBeEmpty();
        var strings = UserStrings(assembly);
        strings.ShouldNotBeEmpty();
        strings.Where(x => x.Contains("psych", StringComparison.OrdinalIgnoreCase)).ShouldBeEmpty("рядки з psych у збірці Onboarding");
    }

    [Fact]
    public void Onboarding_and_psychology_do_not_depend_on_each_other()
    {
        var onboarding = Modules.All.Single(m => m.Name == "Onboarding");
        var psychology = Modules.All.Single(m => m.Name == "Psychology");
        foreach (var (a, b) in new[] { (onboarding, "Psychology"), (psychology, "Onboarding") })
            a.Implementation.GetReferencedAssemblies().Concat(a.Contracts.GetReferencedAssemblies()).Select(x => x.Name!)
                .Where(n => n.StartsWith($"Hrm.Modules.{b}", StringComparison.Ordinal)).ShouldBeEmpty($"{a.Name} посилається на {b}");
    }

    [Fact]
    public void Small_cell_suppression_lives_in_platform()
    {
        // Спільний алгоритм порогу малих груп — у Platform: Onboarding і Psychology беруть його звідти, власних копій немає
        // (Psychology перейшла в PR 1 зрізу 2 психології; StatsSuppression і AggregateThreshold видалено).
        typeof(Hrm.Platform.Analytics.SmallCellSuppression).Assembly.GetName().Name.ShouldBe("Hrm.Platform");
        foreach (var name in new[] { "Onboarding", "Psychology" })
            Modules.All.Single(m => m.Name == name).Implementation.GetTypes()
                .Where(t => t.Namespace?.StartsWith("Hrm.Modules.", StringComparison.Ordinal) == true
                            && (t.Name.Contains("SmallCell", StringComparison.Ordinal) || t.Name.Contains("Suppression", StringComparison.Ordinal)
                                || t.Name.Contains("AggregateThreshold", StringComparison.Ordinal)))
                .ShouldBeEmpty(name);
    }

    [Fact]
    public void Development_knows_no_psychology_notifications_or_other_domain_modules()
    {
        var edges = Actual()["Development"];
        edges.Order().ToList().ShouldBe(["Access", "Audit", "Compensation", "HrAdmin", "Org"], "ADR-0018, ADR-0034: Development посилається лише на Org, Access, Audit, HrAdmin і порт Compensation");
        foreach (var forbidden in new[] { "Psychology", "AiTasks", "Onboarding", "Recruiting", "Processes", "ManagerCabinet", "Files", "CandidatePortal", "Notifications" })
            edges.ShouldNotContain(forbidden, $"Development посилається на {forbidden}");
        var assembly = Modules.All.Single(m => m.Name == "Development").Implementation;
        assembly.GetTypes().Select(t => t.FullName!).Where(n => n.Contains("psych", StringComparison.OrdinalIgnoreCase)).ShouldBeEmpty();
        UserStrings(assembly).Where(x => x.Contains("psych", StringComparison.OrdinalIgnoreCase)).ShouldBeEmpty("рядки з psych у збірці Development");
    }

    [Fact]
    public void Development_event_names_are_stable_and_carry_only_ids_and_codes()
    {
        var events = Modules.All.Single(m => m.Name == "Development").Contracts.GetExportedTypes()
            .Where(t => t.GetCustomAttributes(typeof(Hrm.Platform.Messaging.IntegrationEventAttribute), false).Length > 0).ToList();
        events.SelectMany(t => t.GetCustomAttributes(typeof(Hrm.Platform.Messaging.IntegrationEventAttribute), false).Cast<Hrm.Platform.Messaging.IntegrationEventAttribute>())
            .Select(a => a.Name).Order().ToList()
            .ShouldBe(["development.assessment-due", "development.assessment-released", "development.assessment-requested", "development.assessments-purged",
                "development.assigned", "development.due-soon", "development.event-cancelled", "development.event-reminder", "development.event-rescheduled",
                "development.idp-activated", "development.idp-review-due", "development.idp-updated", "development.monthly-report-ready", "development.overdue",
                "development.plans-purged", "development.program-assigned", "development.purged", "development.rating-requested", "development.request-received", "development.team-digest"]);
        var allowed = new HashSet<string> { "Kind", "Week", "Step", "Version", "Month" };
        foreach (var e in events)
            e.GetProperties().Where(p => p.PropertyType == typeof(string) && !allowed.Contains(p.Name)).Select(p => $"{e.Name}.{p.Name}").ShouldBeEmpty();
    }

    [Fact]
    public void Development_personal_fields_are_sensitive_and_lms_adapters_are_internal()
    {
        var sensitive = typeof(Hrm.Platform.Domain.SensitiveAttribute);
        var assembly = Modules.All.Single(m => m.Name == "Development").Implementation;
        var domain = assembly.GetTypes().Where(t => t.Namespace == "Hrm.Modules.Development.Domain" && t.IsClass).ToList();
        foreach (var (type, property) in new[] { ("Completion", "Score"), ("Completion", "Note"), ("LearnerLink", "LearnerKey") })
            domain.Single(t => t.Name == type).GetProperty(property)!.GetCustomAttributes(sensitive, false).ShouldNotBeEmpty($"{type}.{property} має бути [Sensitive]");
        assembly.GetTypes().Where(t => t.Name.EndsWith("LmsGateway", StringComparison.Ordinal) && t.IsPublic).ShouldBeEmpty("адаптери LMS — internal");
        domain.SelectMany(t => t.GetProperties()).Select(p => p.PropertyType.Namespace ?? "").Where(n => n.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal)).ShouldBeEmpty();
    }

    [Fact]
    public void Veterans_knows_only_org_access_audit_and_nobody_else_knows_veterans_except_notifications()
    {
        var actual = Actual();
        actual["Veterans"].Order().ToList().ShouldBe(["Access", "AiTasks", "Audit", "HrAdmin", "Org"],
            "SDR-0001, ADR-0020: Veterans посилається лише на Org, Access, Audit, стрічку HR Admin і (PR 3) AI Tasks");
        foreach (var forbidden in new[] { "Psychology", "ManagerCabinet", "Recruiting", "Development", "Notifications", "Onboarding", "Files", "Processes", "CandidatePortal" })
            actual["Veterans"].ShouldNotContain(forbidden, $"Veterans посилається на {forbidden}");
        actual.Where(x => x.Value.Contains("Veterans")).Select(x => x.Key).ShouldBe(["Notifications"], "на Contracts Veterans посилається лише Notifications");
        var assembly = Modules.All.Single(m => m.Name == "Veterans").Implementation;
        assembly.GetTypes().Select(t => t.FullName!).Where(n => n.Contains("psych", StringComparison.OrdinalIgnoreCase) && !n.Contains("psych_referral", StringComparison.OrdinalIgnoreCase)).ShouldBeEmpty();
    }

    [Fact]
    public void Veterans_event_names_are_stable_and_carry_only_ids_dates_and_flags()
    {
        var events = Modules.All.Single(m => m.Name == "Veterans").Contracts.GetExportedTypes()
            .Where(t => t.GetCustomAttributes(typeof(Hrm.Platform.Messaging.IntegrationEventAttribute), false).Length > 0).ToList();
        events.SelectMany(t => t.GetCustomAttributes(typeof(Hrm.Platform.Messaging.IntegrationEventAttribute), false).Cast<Hrm.Platform.Messaging.IntegrationEventAttribute>())
            .Select(a => a.Name).Order().ToList()
            .ShouldBe(["veterans.case-handed-over", "veterans.case-purged", "veterans.drafts-ready", "veterans.meeting-soon", "veterans.monitoring-failed", "veterans.next-action-due",
                "veterans.post-purged", "veterans.publication-queued"]);
        // Рядок дозволено лише як код каналу публікації (telegram, email, inapp): категорії, теми й зміст у подіях немає.
        foreach (var e in events)
            e.GetProperties().Where(p => p.PropertyType == typeof(string) && !(e.Name == nameof(Hrm.Modules.Veterans.Contracts.VeteranPublicationQueued) && p.Name == "Channel"))
                .Select(p => $"{e.Name}.{p.Name}").ShouldBeEmpty("події Veterans несуть лише id, дати, прапорці й код каналу");
    }

    [Fact]
    public void Veterans_personal_fields_are_sensitive()
    {
        var sensitive = typeof(Hrm.Platform.Domain.SensitiveAttribute);
        // Моніторинг і дописи (PR 3) — публічний зміст офіційних джерел без ПД: їх не шифрують і не позначають [Sensitive] (Veterans_monitoring_entities_carry_no_person).
        var publicContent = new HashSet<string> { "MonitoringSource", "MonitoringRun", "FoundItem", "Post", "PostEvent", "Publication" };
        var domain = Modules.All.Single(m => m.Name == "Veterans").Implementation.GetTypes()
            .Where(t => t.Namespace == "Hrm.Modules.Veterans.Domain" && t.IsClass && typeof(Hrm.Platform.Domain.Entity).IsAssignableFrom(t) && !publicContent.Contains(t.Name)).ToList();
        domain.ShouldNotBeEmpty();
        var open = new HashSet<string> { "Id", "Version", "CreatedAt", "UpdatedAt", "IsClosed", "IsOpen", "HasNextAction", "RowVersion" };
        foreach (var type in domain)
            type.GetProperties().Where(p => !open.Contains(p.Name) && p.DeclaringType == type && !p.GetCustomAttributes(sensitive, false).Any())
                .Select(p => $"{type.Name}.{p.Name}").ShouldBeEmpty("усі поля Veterans мають бути [Sensitive]");
    }

    /// <summary>Типи, які згадує збірка: базові типи, інтерфейси, поля, властивості, параметри конструкторів і методів, результати методів (з аргументами generic).</summary>
    private static IEnumerable<Type> MentionedTypes(System.Reflection.Assembly assembly)
    {
        const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance
                                                  | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.DeclaredOnly;
        static IEnumerable<Type> Expand(Type? t)
        {
            if (t is null) yield break;
            yield return t;
            if (t.HasElementType) foreach (var x in Expand(t.GetElementType())) yield return x;
            if (t.IsGenericType) foreach (var a in t.GetGenericArguments()) foreach (var x in Expand(a)) yield return x;
        }
        foreach (var type in assembly.GetTypes())
        {
            foreach (var x in Expand(type.BaseType)) yield return x;
            foreach (var i in type.GetInterfaces()) foreach (var x in Expand(i)) yield return x;
            foreach (var f in type.GetFields(all)) foreach (var x in Expand(f.FieldType)) yield return x;
            foreach (var p in type.GetProperties(all)) foreach (var x in Expand(p.PropertyType)) yield return x;
            foreach (var c in type.GetConstructors(all))
                foreach (var p in c.GetParameters()) foreach (var x in Expand(p.ParameterType)) yield return x;
            foreach (var m in type.GetMethods(all))
            {
                foreach (var x in Expand(m.ReturnType)) yield return x;
                foreach (var p in m.GetParameters()) foreach (var x in Expand(p.ParameterType)) yield return x;
            }
        }
    }

    [Fact]
    public void Only_hr_admin_and_veterans_use_the_military_service_feed_and_veterans_uses_nothing_else_of_hr_admin()
    {
        var feed = typeof(Hrm.Modules.HrAdmin.Contracts.VeteransFeed.IMilitaryServiceFeed);
        foreach (var module in Modules.All.Where(m => m.Name is not ("HrAdmin" or "Veterans")))
            MentionedTypes(module.Implementation).Where(t => t.Namespace == feed.Namespace).Select(t => t.FullName).Distinct()
                .ShouldBeEmpty($"ADR-0020: стрічку статусу служби використовує лише Veterans, а не {module.Name}");
        // Хости (Web, Worker) теж не беруть стрічку напряму.
        foreach (var host in Hosts)
            MentionedTypes(host).Where(t => t.Namespace == feed.Namespace).ShouldBeEmpty($"ADR-0020: хост {host.GetName().Name} не бере стрічку напряму");

        var hrAdminContracts = feed.Assembly;
        var veterans = Modules.All.Single(m => m.Name == "Veterans").Implementation;
        MentionedTypes(veterans).Where(t => t.Assembly == hrAdminContracts && t.Namespace != feed.Namespace).Select(t => t.FullName).Distinct()
            .ShouldBeEmpty("ADR-0020: з HR Admin Veterans бере лише IMilitaryServiceFeed");
        MentionedTypes(veterans).ShouldContain(feed);
    }

    private static readonly System.Reflection.Assembly[] Hosts = [typeof(Program).Assembly, typeof(workerhost::Hrm.Worker.Jobs.VeteransMilitaryLinkJob).Assembly];

    /// <summary>
    /// Посилання на типи з метаданих збірки (таблиця TypeRef: кожен тип іншої збірки, згаданий будь-де — у сигнатурах, атрибутах, generic-аргументах і в тілах
    /// методів, зокрема в лямбдах і async-машинах), як (збірка, простір імен, ім'я). Вкладені типи — за зовнішнім.
    /// </summary>
    private static IEnumerable<(string Assembly, string Namespace, string Name)> ReferencedTypes(System.Reflection.Assembly assembly)
    {
        using var stream = File.OpenRead(assembly.Location);
        using var pe = new System.Reflection.PortableExecutable.PEReader(stream);
        var reader = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
        var result = new List<(string, string, string)>();
        foreach (var handle in reader.TypeReferences)
        {
            var type = reader.GetTypeReference(handle);
            var name = reader.GetString(type.Name);
            while (type.ResolutionScope.Kind == System.Reflection.Metadata.HandleKind.TypeReference)
                type = reader.GetTypeReference((System.Reflection.Metadata.TypeReferenceHandle)type.ResolutionScope);
            if (type.ResolutionScope.Kind != System.Reflection.Metadata.HandleKind.AssemblyReference) continue;
            var scope = reader.GetAssemblyReference((System.Reflection.Metadata.AssemblyReferenceHandle)type.ResolutionScope);
            result.Add((reader.GetString(scope.Name), reader.GetString(type.Namespace), name));
        }
        return result;
    }

    /// <summary>
    /// Те саме на рівні IL (тіла методів, лямбди, локальні змінні, виклики): жоден модуль, крім HR Admin і Veterans, і жоден хост не посилається на простір імен
    /// стрічки; Veterans з Contracts HR Admin посилається лише на нього.
    /// </summary>
    [Fact]
    public void At_il_level_only_veterans_references_the_military_service_feed_and_nothing_else_of_hr_admin_contracts()
    {
        var feed = typeof(Hrm.Modules.HrAdmin.Contracts.VeteransFeed.IMilitaryServiceFeed);
        var contracts = feed.Assembly.GetName().Name!;
        foreach (var assembly in Modules.All.Where(m => m.Name is not ("HrAdmin" or "Veterans")).SelectMany(m => new[] { m.Implementation, m.Contracts }).Concat(Hosts))
            ReferencedTypes(assembly).Where(t => t.Assembly == contracts && t.Namespace == feed.Namespace).Select(t => t.Name).Distinct()
                .ShouldBeEmpty($"ADR-0020: {assembly.GetName().Name} посилається на стрічку статусу служби");
        var veterans = ReferencedTypes(Modules.All.Single(m => m.Name == "Veterans").Implementation).Where(t => t.Assembly == contracts).ToList();
        veterans.Where(t => t.Namespace != feed.Namespace).Select(t => $"{t.Namespace}.{t.Name}").Distinct()
            .ShouldBeEmpty("ADR-0020: з Contracts HR Admin Veterans бере лише стрічку статусу служби");
        veterans.Select(t => t.Name).ShouldContain(nameof(Hrm.Modules.HrAdmin.Contracts.VeteransFeed.IMilitaryServiceFeed));
    }

    [Fact]
    public void The_military_service_feed_contract_carries_only_the_change_id_person_kind_and_date()
    {
        var ns = typeof(Hrm.Modules.HrAdmin.Contracts.VeteransFeed.IMilitaryServiceFeed).Namespace;
        typeof(Hrm.Modules.HrAdmin.Contracts.VeteransFeed.IMilitaryServiceFeed).Assembly.GetExportedTypes().Where(t => t.Namespace == ns).Select(t => t.Name).Order().ToList()
            .ShouldBe(["IMilitaryServiceFeed", "MilitaryServiceChange", "MilitaryServiceChanges", "MilitaryServicePage"]);
        typeof(Hrm.Modules.HrAdmin.Contracts.VeteransFeed.MilitaryServiceChange).GetProperties().Select(p => $"{p.Name}:{p.PropertyType.Name}").Order().ToList()
            .ShouldBe(["Change:String", "ChangedOn:DateOnly", "ChangeId:Guid", "PersonId:Guid"]);
        typeof(Hrm.Modules.HrAdmin.Contracts.VeteransFeed.MilitaryServicePage).GetProperties().Select(p => p.Name).Order().ToList().ShouldBe(["Items", "NextCursor"]);
        typeof(Hrm.Modules.HrAdmin.Contracts.VeteransFeed.IMilitaryServiceFeed).GetMethods().Select(m => m.Name).Order().ToList()
            .ShouldBe(["CursorAt", "CursorTime", "IsAvailable", "ListServiceChanges"]);
        // Інші контракти HR Admin без військових полів; подій не додано (Hr_admin_event_names_are_stable).
        typeof(Hrm.Modules.HrAdmin.Contracts.VeteransFeed.MilitaryServiceChanges).GetFields().Select(f => (string)f.GetValue(null)!).Order().ToList()
            .ShouldBe(["demobilized", "mobilized"]);
    }
}
