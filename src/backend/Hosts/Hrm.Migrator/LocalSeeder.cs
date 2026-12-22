using Hrm.Modules.Access.Domain;
using Hrm.Modules.AiTasks.Domain;
using Hrm.Modules.AiTasks.Infrastructure;
using Hrm.Modules.Compensation.Contracts;
using Hrm.Modules.Files;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Domain;
using Hrm.Modules.HrAdmin.Infrastructure;
using Hrm.Modules.Processes.Contracts;
using Hrm.Modules.Processes.Infrastructure;
using Hrm.Modules.ManagerCabinet;
using Hrm.Modules.Access.Infrastructure;
using Hrm.Modules.Onboarding.Application;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Onboarding.Domain;
using Hrm.Modules.Onboarding.Infrastructure;
using Hrm.Modules.Org.Application;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Org.Domain;
using Hrm.Modules.Org.Infrastructure;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Psychology.Domain;
using Hrm.Modules.Psychology.Infrastructure;
using Hrm.Modules.Settings.Domain;
using VetStages = Hrm.Modules.Veterans.Domain.VeteranStages;
using VetCaseEvent = Hrm.Modules.Veterans.Domain.CaseEvent;
using Hrm.Modules.Veterans.Domain;
using Hrm.Modules.Veterans.Infrastructure;
using Hrm.Modules.Settings.Infrastructure;
using Hrm.Platform.Messaging;
using Hrm.Platform.Modules;
using Hrm.Platform.Security;
using Hrm.Platform.Web;
using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Modules.Reports.Contracts;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Migrator;

/// <summary>Лише Local: вмикає тогли зрізу (крім files.antivirus), імпортує зразок оргструктури й видає ролі тестовим користувачам realm hrm-local. Ідемпотентно.</summary>
internal static class LocalSeeder
{
    private const string SampleSource = "file:org";
    private const string SalesDepartment = "D-SALES";

    private sealed record SeedUser(string Subject, string Name, (string Role, ScopeKind Scope)[] Roles);

    private static readonly SeedUser[] Users =
    [
        new("11111111-1111-4111-8111-111111111111", "Рекрутер Тестовий", [("recruiter", ScopeKind.Subtree)]),
        new("22222222-2222-4222-8222-222222222222", "Керівник Тестовий", [("hiring_manager", ScopeKind.Subtree)]),
        new("33333333-3333-4333-8333-333333333333", "Кадровик Тестовий", [("hr_admin", ScopeKind.All), ("it_admin", ScopeKind.All)]),
        new("44444444-4444-4444-8444-444444444444", "Безпека Тестова", [("security", ScopeKind.All)]),
        new("55555555-5555-4555-8555-555555555555", "Наставник Тестовий", [("employee", ScopeKind.Own)]),
        new("66666666-6666-4666-8666-666666666666", "ІТ Тестовий", [("it_admin", ScopeKind.Subtree)]),
        new("77777777-7777-4777-8777-777777777777", "АГС Тестова", [("facilities", ScopeKind.Subtree)]),
        new("88888888-8888-4888-8888-888888888888", "Новачок Вигаданий", [("employee", ScopeKind.Own)]),
        new(EmployeeSubject, "Працівник Тестовий", [("employee", ScopeKind.Own)]),
        // HRBP кабінету керівника: область — лише «Полтавський кластер» (див. SeedUsers), не зразок оргструктури.
        new(HrbpSubject, "HRBP Тестовий", [("hrbp", ScopeKind.Subtree)]),
        // Військовий облік (ADR-0017): вигадані користувачі без жодних даних; hr_admin цих даних не бачить.
        new(MilitaryClerkSubject, "Військовий облік Тестовий", [("military_clerk", ScopeKind.All)]),
        new(MilitaryLeadSubject, "Відповідальний ВО Тестовий", [("military_lead", ScopeKind.Subtree)]),
        // Розвиток персоналу (ADR-0018): вигаданий адміністратор навчання з областю «все».
        new(LearningAdminSubject, "Навчання Тестовий", [("learning_admin", ScopeKind.All)]),
        // Ветеранський напрям (SDR-0001): вигадані координатор (піддерево зразка) і відповідальний (область «все»); hr_admin, hrbp і керівники карток не бачать.
        new(VeteranCoordinatorSubject, "Координатор ветеранів Тестовий", [("veteran_coordinator", ScopeKind.Subtree)]),
        new(VeteranLeadSubject, "Відповідальний за ветеранів Тестовий", [("veteran_lead", ScopeKind.All)]),
        // Компенсації (ADR-0021): вигадана C&B з областю «все» — діапазони, статистика окладів, список нижче діапазону, алерт окладів.
        new(CnbSubject, "C&B Тестова", [("cnb", ScopeKind.All)]),
        // Погоджувач окладів без права hradmin.hr-event.pay: бачить і погоджує запит на зміну окладу, але суми не бачить (Q-210, підпитання «а»).
        new(PayApproverSubject, "Погоджувач Тестовий", [(PayApproverRole, ScopeKind.Subtree)]),
        // Другий керівник того самого відділу (стенд: перевірка «рішення лише на власній вакансії»); вигаданий, без даних.
        new(ManagerBSubject, "Керівник Другий Тестовий", [("hiring_manager", ScopeKind.Subtree)])
    ];

    private const string ManagerBSubject = "50505050-5050-4050-8050-505050505050";

    private const string PayApproverRole = "pay_approver";
    private const string PayApproverSubject = "40404040-4040-4040-8040-404040404040";

    // Вигадані користувачі психологічної підтримки (realm hrm-local); жодного змісту консультацій.
    private const string RecruiterSubject = "11111111-1111-4111-8111-111111111111";
    private const string ManagerSubject = "22222222-2222-4222-8222-222222222222";
    private const string HrSubject = "33333333-3333-4333-8333-333333333333";
    private const string MentorSubject = "55555555-5555-4555-8555-555555555555";
    private const string EmployeeSubject = "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb";
    private const string HrbpSubject = "cccccccc-cccc-4ccc-8ccc-cccccccccccc";
    private const string MilitaryClerkSubject = "dddddddd-dddd-4ddd-8ddd-dddddddddddd";
    private const string MilitaryLeadSubject = "eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee";
    private const string LearningAdminSubject = "ffffffff-ffff-4fff-8fff-ffffffffffff";
    private const string VeteranCoordinatorSubject = "10101010-1010-4010-8010-101010101010";
    private const string VeteranLeadSubject = "20202020-2020-4020-8020-202020202020";
    private const string CnbSubject = "30303030-3030-4030-8030-303030303030";
    private const string PsychologistSubject = "99999999-9999-4999-8999-999999999999";
    private const string PsychLeadSubject = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa";

    /// <param name="importSample">false — без зразка оргструктури, як на тестовому стенді (тести сіду стенду проходять той самий шлях).</param>
    public static async Task Run(IServiceProvider services, CancellationToken ct = default, bool importSample = true)
    {
        await using var scope = services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        await SeedAgent(sp.GetRequiredService<AiDbContext>(), sp.GetRequiredService<IConfiguration>().GetSection("AiTasks:LocalAgent"), sp.GetRequiredService<TimeProvider>(), ct);
        await SeedToggles(sp.GetRequiredService<SettingsDbContext>(), ct);
        if (importSample) await ImportSample(sp, ct);
        var sales = await sp.GetRequiredService<OrgDbContext>().Departments.AsNoTracking()
            .Where(d => d.Source == SampleSource && d.ExtRef == SalesDepartment)
            .Select(d => (Guid?)d.Id).FirstOrDefaultAsync(ct);
        var poltava = await PoltavaSeed.SeedOrg(sp.GetRequiredService<OrgDbContext>(), sp.GetRequiredService<TimeProvider>(), ct);
        // Шапка кабінету показує дату імпорту за джерелами підрозділів області: сід-джерела теж мають запис про імпорт.
        await EnsureImportRun(sp.GetRequiredService<OrgDbContext>(), SampleSource, sp.GetRequiredService<TimeProvider>(), ct);
        await EnsureImportRun(sp.GetRequiredService<OrgDbContext>(), PoltavaSeed.Source, sp.GetRequiredService<TimeProvider>(), ct);
        await SeedAbsences(sp, ct);
        await SeedUsers(sp.GetRequiredService<AccessDbContext>(), sales, poltava, StandDemoSeed.Enabled(sp.GetRequiredService<IConfiguration>()), ct);
        await SeedPsychology(sp, ct);
        await SeedPoltavaWork(sp, ct);
        await SeedStand(sp, ct);
        if (sales is { } root) await SeedOnboarding(sp.GetRequiredService<OnboardingDbContext>(), sp.GetRequiredService<AccessDbContext>(), sp.GetRequiredService<OrgDbContext>(), root, sp.GetRequiredService<TimeProvider>(), ct);
        if (sales is { } requestRoot) await SeedHrRequests(sp, requestRoot, ct);
        if (sales is { } learningRoot) await SeedLearning(sp, learningRoot, ct);
        if (sales is { } rulesRoot) await SeedLearningRules(sp, rulesRoot, ct);
        if (sales is { } reserveRoot) await SeedReserve(sp, reserveRoot, ct);
        await SeedPlans(sp, ct);
        if (sales is { } assessmentRoot) await SeedAssessments(sp, assessmentRoot, ct);
        if (sales is { } veteransRoot) await SeedVeterans(sp, veteransRoot, ct);
        await SeedVeteranSources(sp.GetRequiredService<VeteransDbContext>(), ct);
        await SeedControl(sp, ct);
        if (sales is { } eventsRoot) await SeedHrEvents(sp, eventsRoot, ct);
        if (sales is { } exitRoot) await SeedOffboarding(sp.GetRequiredService<OnboardingDbContext>(), sp.GetRequiredService<AccessDbContext>(), sp.GetRequiredService<OrgDbContext>(), exitRoot, sp.GetRequiredService<TimeProvider>(), ct);
        await SeedCompensation(sp, ct);
        await SeedReports(sp, ct);
        await SeedEngagement(sp, sales, poltava, ct);
    }

    /// <summary>eNPS, план заходів, КРІ й календар на вигаданих даних: зразок (керівник) і «Полтавський кластер» (HRBP і другий керівник).</summary>
    private static async Task SeedEngagement(IServiceProvider sp, Guid? sales, Guid? poltava, CancellationToken ct)
    {
        var users = await sp.GetRequiredService<AccessDbContext>().Users.AsNoTracking().Where(u => u.KeycloakId == ManagerSubject || u.KeycloakId == HrbpSubject)
            .ToDictionaryAsync(u => u.KeycloakId, u => u.Id, ct);
        if (sales is { } a) await EngagementSeed.Run(sp, a, users.TryGetValue(ManagerSubject, out var m) ? m : null, ct);
        if (poltava is { } b) await EngagementSeed.Run(sp, b, users.TryGetValue(HrbpSubject, out var h) ? h : null, ct);
    }

    /// <summary>
    /// Local: знімки HR-метрик одразу після сідів — перший прохід будує бекфіл (reports.backfill-months, позначки наближеності) і відкриті місяці.
    /// Повторний запуск лише перераховує датовані факти (без запису незмінених місяців). Далі — оцінка алертів (тогл reports.alerts).
    /// </summary>
    private static async Task SeedReports(IServiceProvider sp, CancellationToken ct)
    {
        var jobs = sp.GetRequiredService<IReportsJobs>();
        await jobs.RunSnapshot(ct);
        await jobs.RunAlerts(ct);
    }

    /// <summary>
    /// Local: вигадані зарплатні діапазони із заглушки (<c>Compensation:Adapter=stub</c>, один раз) і знімок окладів поточного й попереднього місяців.
    /// Ідемпотентно: повторний запуск не міняє діапазонів і лише перебудовує відкриті місяці знімка.
    /// </summary>
    private static async Task SeedCompensation(IServiceProvider sp, CancellationToken ct)
    {
        var jobs = sp.GetRequiredService<ICompensationJobs>();
        await jobs.LoadStubRanges(ct);
        await PayrollSeed.SeedOrg(sp.GetRequiredService<OrgDbContext>(), PoltavaSeed.Today(sp.GetRequiredService<TimeProvider>()), ct);
        await EnsureImportRun(sp.GetRequiredService<OrgDbContext>(), PayrollSeed.Source, sp.GetRequiredService<TimeProvider>(), ct);
        await jobs.RunSalarySnapshot(ct);
        // Контроль ФОП: вигадані бюджет і нарахування трьох останніх місяців (один раз) і чернетки звіту.
        await jobs.LoadStubPayroll(ct);
        await jobs.RunPayrollReports(ct);
    }

    /// <summary>
    /// Local: заглушка військового обліку створює вигадані записи для осіб зразка (один раз), далі запускаються нічна перевірка даних і фази строків,
    /// щоб одразу були видні пороги, події й правила. Усе ідемпотентне: повторний запуск нічого не дублює.
    /// </summary>
    private static async Task SeedControl(IServiceProvider sp, CancellationToken ct)
    {
        var jobs = sp.GetRequiredService<IHrControlJobs>();
        var db = sp.GetRequiredService<HrAdminDbContext>();
        if (!await db.MilitaryImports.AnyAsync(ct)) await jobs.RunMilitarySync(ct);
        await jobs.RunDataCheck(false, ct);
        await jobs.RunDeadlines(ct);
    }

    /// <summary>
    /// Кадрові події (TDD hr-events-orders, PR 1): три ручні події для працівників зразка (вигадані дані) від «Кадровик Тестовий» — переведення на кроці
    /// «Дані й документи», зміна окладу з наказом у 1С і звільнення. Ідемпотентно: якщо подій ще немає. Тогл hr-events вимкнено — нічого.
    /// </summary>
    private static async Task SeedHrEvents(IServiceProvider sp, Guid department, CancellationToken ct)
    {
        if (!await sp.GetRequiredService<IFeatureToggles>().IsEnabled(HrEventFeatureKeys.Module, ct)) return;
        var db = sp.GetRequiredService<HrAdminDbContext>();
        var subtree = await sp.GetRequiredService<IOrgDirectory>().GetSubtree(department, ct);
        // Охорона за піддеревом: живі події інших підрозділів стенду не заважають демо-відділу.
        if (await db.HrEvents.AnyAsync(e => subtree.Contains(e.DepartmentId), ct)) return;
        var access = sp.GetRequiredService<AccessDbContext>();
        if (await access.Users.AsNoTracking().Where(u => u.KeycloakId == HrSubject).Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct) is not { } hr) return;
        var employments = await sp.GetRequiredService<IEmploymentFacts>().ListActiveEmployments(subtree, null, null, 3, ct);
        if (employments.Count < 3) return;
        var time = sp.GetRequiredService<TimeProvider>();
        var now = time.GetUtcNow();
        var today = Hrm.Modules.HrAdmin.Application.Kyiv.Today(time);
        var terms = HrEventTerms.Default;
        var target = subtree.FirstOrDefault(d => d != employments[0].DepartmentId);
        HrEvent Open(string kind, ActiveEmployment e, DateOnly date, Guid? targetDepartment) =>
            HrEvent.Open(kind, HrEventOrigins.Manual, null, null, e.PersonId, e.EmploymentId, e.DepartmentId, targetDepartment, null, null, date, null,
                HrEventCatalog.StepsFor(kind, HrEventCatalog.DefaultDocNetKinds, HrEventCatalog.DefaultConfirmKinds),
                kind == HrEventKinds.Transfer ? [HrEventCheckCodes.StaffingUnitMissing] : [],
                false, hr, now, today, terms);
        var transfer = Open(HrEventKinds.Transfer, employments[0], today.AddDays(14), target == Guid.Empty ? employments[0].DepartmentId : target);
        var salary = Open(HrEventKinds.SalaryChange, employments[1], today.AddDays(10), null);
        salary.CompleteStep(HrEventSteps.Prepare, HrEventDoneOrigins.Manual, hr, now, today, terms, null, null, "");
        salary.CompleteStep(HrEventSteps.OneC, HrEventDoneOrigins.Manual, hr, now, today, terms, "15-ос", today, "");
        var dismissal = Open(HrEventKinds.Dismissal, employments[2], today.AddDays(21), null);
        db.HrEvents.AddRange(transfer, salary, dismissal);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Дві вигадані справи звільнення за шаблоном «за замовчуванням»: одна в роботі (останній день за тиждень), друга після останнього дня
    /// («звільнено», відкриті пункти). Без реальних людей і причин: лише категорія. Ідемпотентно (за ПІБ справи).
    /// </summary>
    private static async Task SeedOffboarding(
        OnboardingDbContext db, AccessDbContext access, OrgDbContext org, Guid department, TimeProvider time, CancellationToken ct)
    {
        const string InProgressName = "Звільненко Тест Вигаданий";
        const string SeparatedName = "Відійшов Тест Вигаданий";
        if (await db.ExitCases.AnyAsync(c => c.LeaverName == InProgressName, ct)) return;
        var templateId = await db.Templates.AsNoTracking().Where(t => t.IsDefault && t.Active && t.Process == TemplateProcesses.Offboarding)
            .Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct);
        if (templateId is null) return;
        var items = await db.Items.AsNoTracking().Where(i => i.TemplateId == templateId && i.Process == TemplateProcesses.Offboarding)
            .OrderBy(i => i.SortOrder).ToListAsync(ct);
        var departmentName = await org.Departments.AsNoTracking().Where(d => d.Id == department).Select(d => d.Name).FirstAsync(ct);
        var manager = await access.Users.AsNoTracking().Where(u => u.KeycloakId == ManagerSubject).Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);

        foreach (var (name, lastDay, separated) in new[] { (InProgressName, today.AddDays(7), false), (SeparatedName, today.AddDays(-1), true) })
        {
            var c = ExitCase.Create(ExitSources.Manual, null, null, null, name, null, department, departmentName, null, "Агроном", manager, templateId.Value,
                lastDay, lastDay.AddDays(-14), ExitReasonCategories.Voluntary);
            db.ExitCases.Add(c);
            foreach (var item in items)
                db.ExitTasks.Add(ExitTask.Create(c, item.Id, item.Phase, item.Category, item.Title, item.Description, item.AssigneeKind, item.AssigneeRole,
                    item.OffsetDays, null, false, item.RequiresApproval, item.SortOrder, item.ProcessStep, today));
            if (separated) c.Separate(items.Count);
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Чотири вигадані запити «Інше питання до HR» від «Керівника Тестового» (чернетка, на погодженні, погоджений, виконаний) без працівників і ПІБ:
    /// лише підрозділ. Погодження рішенням «Кадровика Тестового». Ідемпотентно (якщо запити вже є, нічого не робить).
    /// </summary>
    private static async Task SeedHrRequests(IServiceProvider sp, Guid department, CancellationToken ct)
    {
        var db = sp.GetRequiredService<HrAdminDbContext>();
        // Охорона за підрозділом (а не «будь-який запит»): на стенді з живими запитами демо-відділ однаково отримує свої.
        if (await db.Requests.AnyAsync(r => r.DepartmentId == department && r.TypeCode == HrRequestTypes.HrQuestion, ct)) return;
        var access = sp.GetRequiredService<AccessDbContext>();
        Task<Guid?> Id(string subject) => access.Users.AsNoTracking().Where(u => u.KeycloakId == subject).Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct);
        if (await Id(ManagerSubject) is not { } manager || await Id(HrSubject) is not { } hr) return;
        var type = await db.Types.AsNoTracking().FirstOrDefaultAsync(t => t.Code == HrRequestTypes.HrQuestion, ct);
        var departmentName = await sp.GetRequiredService<OrgDbContext>().Departments.AsNoTracking().Where(d => d.Id == department).Select(d => d.Name).FirstOrDefaultAsync(ct);
        if (type is null || departmentName is null) return;
        var protector = sp.GetRequiredService<IFieldProtector>();
        var engine = sp.GetRequiredService<IProcessEngine>();
        var processes = sp.GetRequiredService<ProcessesDbContext>();
        var time = sp.GetRequiredService<TimeProvider>();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);

        foreach (var (text, stage) in new[]
                 {
                     ("Потрібна довідка про робочий графік відділу.", "draft"), ("Уточніть порядок оформлення відпусток у відділі.", "in_approval"),
                     ("Потрібен приклад оформлення наказу про відрядження.", "approved"), ("Чи є шаблон заяви на матеріальну допомогу?", "done")
                 })
        {
            var r = HrRequest.NewDraft(type, manager, department, departmentName);
            var json = RequestForms.Canonical(new HrQuestionForm("documents", text));
            r.SetContent(protector.Protect(json, $"hradmin.hr_request:{r.Id}:payload"), department, departmentName, null, null, "", "", null);
            db.Requests.Add(r);
            await db.SaveChangesAsync(ct);
            if (stage == "draft") continue;

            var now = time.GetUtcNow();
            r.Submit(now, today.AddDays(type.SlaDays), null);
            await db.SaveChangesAsync(ct);
            var started = await engine.Start(new ProcessStart(
                HrAdminProcess.KeyOf(type.Code), HrAdminProcess.SourceModule, r.Id, department, type.DecidePermission, manager, $"Погодити запит: {type.Name}",
                $"{HrRequestNumber.Format(r.Number)}: {departmentName}", $"/hr-requests/{r.Id}", r.DueOn,
                new Dictionary<string, string> { ["request_id"] = r.Id.ToString(), ["type"] = type.Code }), ct);
            r.ProcessStarted(started.RunId, started.Engine, type.Code, type.DecidePermission);
            await db.SaveChangesAsync(ct);
            if (stage == "in_approval") continue;

            var run = await processes.Runs.FirstAsync(x => x.Id == started.RunId, ct);
            run.Complete(ProcessOutcomes.Approved, hr, null, now);
            await processes.SaveChangesAsync(ct);
            r.ApplyOutcome(HrRequestOutcomes.Approved, hr, now, "", false, "", started.RunId);
            if (stage == "done") r.MarkDone(hr, now, "");
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>
    /// Стартовий перелік офіційних джерел AI-моніторингу (БВ-1): лише публічні сайти й сторінки. Один раз — якщо джерел ще немає (адміністратор міг їх змінити).
    /// </summary>
    private static async Task SeedVeteranSources(VeteransDbContext db, CancellationToken ct)
    {
        if (await db.Sources.AnyAsync(ct)) return;
        (string Name, string Url, string Kind, string Domain)[] sources =
        [
            ("Мінветеранів", "https://mva.gov.ua", SourceKinds.Site, "mva.gov.ua"),
            ("Ветеран PRO", "https://veteranpro.gov.ua", SourceKinds.Site, "veteranpro.gov.ua"),
            ("Український ветеранський фонд", "https://veteranfund.com.ua", SourceKinds.Site, "veteranfund.com.ua"),
            ("НСЗУ", "https://nszu.gov.ua", SourceKinds.Site, "nszu.gov.ua"),
            ("МОЗ України", "https://moz.gov.ua", SourceKinds.Site, "moz.gov.ua"),
            ("Юридична сотня", "https://legal100.org.ua", SourceKinds.Site, "legal100.org.ua"),
            ("Принцип", "https://pryncyp.org", SourceKinds.Site, "pryncyp.org"),
            ("Український ветеранський фонд у Facebook", "https://www.facebook.com/veteranfundua", SourceKinds.Facebook, "facebook.com"),
            ("Мінветеранів у Facebook", "https://www.facebook.com/mva.gov.ua", SourceKinds.Facebook, "facebook.com")
        ];
        foreach (var (name, url, kind, domain) in sources) db.Sources.Add(new MonitoringSource(name, url, kind, [domain], true));
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Ветеранський напрям: п'ять вигаданих карток В-001…В-005 для осіб зразка оргструктури, запити й наступні дії (шифр як у застосунку). Один раз:
    /// якщо картки вже є, нічого не додається. Жодних реальних даних; тексти вигадані й нейтральні.
    /// </summary>
    private static async Task SeedVeterans(IServiceProvider sp, Guid department, CancellationToken ct)
    {
        var db = sp.GetRequiredService<VeteransDbContext>();
        if (await db.Cases.AnyAsync(ct)) return;
        var access = sp.GetRequiredService<AccessDbContext>();
        Task<Guid?> Id(string subject) => access.Users.AsNoTracking().Where(u => u.KeycloakId == subject).Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct);
        if (await Id(VeteranCoordinatorSubject) is not { } coordinator || await Id(VeteranLeadSubject) is not { } lead) return;
        var subtree = await sp.GetRequiredService<IOrgDirectory>().GetSubtree(department, ct);
        var employments = (await sp.GetRequiredService<IEmploymentFacts>().ListActiveEmployments(subtree, null, null, 50, ct))
            .GroupBy(e => e.PersonId).Select(g => g.First()).Take(5).ToList();
        var protector = sp.GetRequiredService<IFieldProtector>();
        var time = sp.GetRequiredService<TimeProvider>();
        var now = time.GetUtcNow();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);
        string Seal(string? text, string context) => string.IsNullOrWhiteSpace(text) ? "" : protector.Protect(text, context);
        (string Category, string Stage, string Topic, string Title, string? Action, int? DueDays, string Contact, int? MeetingDays, bool Lead)[] plan =
        [
            (VeteranCategories.Veteran, VetStages.Active, "workplace", "Вигадане: облаштування робочого місця", "Вигадане: погодити з АГС зміну місця", 1, VeteranContactChannels.InPerson, 5, false),
            (VeteranCategories.Demobilized, VetStages.Intake, "schedule", "Вигадане: гнучкий графік на перший місяць", "Вигадане: обговорити графік з керівником", 0, VeteranContactChannels.Phone, null, false),
            (VeteranCategories.Serving, VetStages.Active, "documents", "Вигадане: підготовка довідок", "Вигадане: зібрати перелік документів", -2, VeteranContactChannels.Email, 2, true),
            (VeteranCategories.Veteran, VetStages.Adaptation, "education", "Вигадане: курс підвищення кваліфікації", null, null, VeteranContactChannels.Telegram, null, false),
            (VeteranCategories.Veteran, VetStages.Intake, "other", "Вигадане: первинна розмова", "Вигадане: призначити першу зустріч", 3, VeteranContactChannels.InApp, 7, false)
        ];
        for (var i = 0; i < employments.Count && i < plan.Length; i++)
        {
            var p = plan[i];
            var owner = p.Lead ? lead : coordinator;
            var caseId = Guid.CreateVersion7();
            var card = VeteranCase.Create(caseId, employments[i].PersonId, employments[i].DepartmentId, p.Category, p.Stage, owner, today.AddDays(-14), today.AddDays(-14),
                p.Contact, p.MeetingDays is { } m ? today.AddDays(m) : null, false, "", VeteranCaseSources.Manual);
            db.Cases.Add(card);
            await db.SaveChangesAsync(ct);
            var requestId = Guid.CreateVersion7();
            var request = SupportRequest.Create(requestId, caseId, p.Topic, Seal(p.Title, $"veterans.support_request:{requestId}:title"), today.AddDays(-10), null);
            if (p.Action is not null && p.DueDays is { } d)
                request.SetNextAction(Seal(p.Action, $"veterans.support_request:{requestId}:next_action_text"), owner, "", today.AddDays(d));
            db.Requests.Add(request);
            var eventId = Guid.CreateVersion7();
            db.Events.Add(VetCaseEvent.Create(eventId, caseId, null, now.AddDays(-14), owner, Hrm.Modules.Veterans.Domain.CaseEventKinds.Opened,
                protector.Protect("{\"changes\":null,\"note\":null}", $"veterans.case_event:{eventId}:data")));
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>
    /// Навчання (Local): заглушка LMS застосовується один раз (12 вигаданих курсів і проходження осіб зразка), далі вигаданий курс HRM «Охорона праці
    /// (вигадане)» призначається людям зразка з дедлайнами +3, +10 і −2 дні (видно всі кроки нагадувань), і створюється один погоджений запит
    /// «навчання» (передано адміністратору навчання). Ідемпотентно: сід лише на порожньому каталозі й без запитів «навчання».
    /// </summary>
    /// <param name="runJobs">false — стенд (демо-відділ): без глобальних джоб LMS і щоденних нагадувань, які зачепили б призначення реальних тестувальників.</param>
    private static async Task SeedLearning(IServiceProvider sp, Guid department, CancellationToken ct, bool runJobs = true)
    {
        var db = sp.GetRequiredService<DevelopmentDbContext>();
        var time = sp.GetRequiredService<TimeProvider>();
        var jobs = sp.GetRequiredService<IDevelopmentJobs>();
        if (runJobs && !await db.Courses.AnyAsync(ct)) await jobs.RunLmsPull(ct);
        var access = sp.GetRequiredService<AccessDbContext>();
        Task<Guid?> Id(string subject) => access.Users.AsNoTracking().Where(u => u.KeycloakId == subject).Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct);
        var admin = await Id(LearningAdminSubject);
        const string title = "Охорона праці (вигадане)";
        if (admin is not null && !await db.Courses.AnyAsync(c => c.Title == title, ct))
        {
            var facts = sp.GetRequiredService<IEmploymentFacts>();
            var subtree = await sp.GetRequiredService<IOrgDirectory>().GetSubtree(department, ct);
            var employments = await facts.ListActiveEmployments(subtree, null, null, 100, ct);
            var users = sp.GetRequiredService<IAccessDirectory>();
            var course = Course.NewHrm(title, "Вигаданий навчальний центр", CourseDirections.Safety, CourseFormats.Classroom, 4m, null, "Вигаданий обов'язковий курс для демонстрації нагадувань.", 30);
            db.Courses.Add(course);
            var now = time.GetUtcNow();
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);
            int[] offsets = [3, 10, -2];
            var batch = new AssignmentBatch(Guid.CreateVersion7(), course.Id, AssignmentKinds.Mandatory, null, null, [department], null, admin.Value, now);
            var i = 0;
            foreach (var e in employments)
            {
                var user = await users.FindUserByEmployee(e.PersonId, ct);
                var due = today.AddDays(i < offsets.Length ? offsets[i] : 30);
                db.Assignments.Add(Assignment.Create(Guid.CreateVersion7(), course.Id, e.PersonId, e.EmploymentId, e.DepartmentId, user, AssignmentKinds.Mandatory,
                    AssignmentSources.Bulk, batch.Id.ToString(), admin, now, due, EnrolStatuses.NotNeeded));
                i++;
            }
            batch.Count(i, 0, 0);
            db.Batches.Add(batch);
            await db.SaveChangesAsync(ct);
            if (runJobs) await jobs.RunDaily(ct);
        }
        await SeedTrainingRequest(sp, department, ct);
    }

    /// <summary>
    /// Програми й правила (Local, зріз 2 розвитку): вигадана програма «Адаптація механізатора (вигадана)» з трьох курсів каталогу, активні правила
    /// <c>hire</c> → програма і <c>transfer</c> → курс для підрозділу зразка. Перший прохід виявлення заповнює знімок (і дає прийоми), потім одне вигадане
    /// переведення (інша штатна одиниця з іншою посадою в тому самому піддереві) і другий прохід — подія <c>transfer</c>, яку застосовує
    /// <c>development-sync</c>. Ідемпотентно: за назвою програми.
    /// </summary>
    private static async Task SeedLearningRules(IServiceProvider sp, Guid department, CancellationToken ct)
    {
        var toggles = sp.GetRequiredService<IFeatureToggles>();
        if (!await toggles.IsEnabled(DevelopmentFeatureKeys.Module, ct) || !await toggles.IsEnabled(DevelopmentFeatureKeys.Rules, ct)) return;
        var db = sp.GetRequiredService<DevelopmentDbContext>();
        const string title = "Адаптація механізатора (вигадана)";
        if (await db.Programs.AnyAsync(p => p.Title == title, ct)) return;
        var access = sp.GetRequiredService<AccessDbContext>();
        var admin = await access.Users.AsNoTracking().Where(u => u.KeycloakId == LearningAdminSubject).Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct);
        var courses = await db.Courses.AsNoTracking().Where(c => c.Status == CourseStatuses.Active).OrderBy(c => c.Title).Take(3).ToListAsync(ct);
        if (admin is null || courses.Count < 2) return;
        var time = sp.GetRequiredService<TimeProvider>();
        var now = time.GetUtcNow();
        var program = new LearningProgram(title, "Вигадана програма для демонстрації автопризначення: перші тижні на посаді.", admin.Value);
        db.Programs.Add(program);
        for (var i = 0; i < courses.Count; i++)
            db.ProgramCourses.Add(new ProgramCourse(program.Id, courses[i].Id, i, i < 2 ? AssignmentKinds.Mandatory : AssignmentKinds.Recommended, i == 0 ? 14 : 30));
        var hire = new AssignmentRule("Новим працівникам — адаптація (вигадане)", LearningTriggers.Hire, RuleTargets.Program, null, program.Id, admin.Value);
        hire.Configure(AssignmentKinds.Mandatory, null, [department], [], true);
        hire.Move(RuleStatuses.Active, now);
        var transfer = new AssignmentRule("Після переведення — курс (вигадане)", LearningTriggers.Transfer, RuleTargets.Course, courses[0].Id, null, admin.Value);
        transfer.Configure(AssignmentKinds.Mandatory, 30, [department], [], true);
        transfer.Move(RuleStatuses.Active, now);
        db.Rules.AddRange(hire, transfer);
        await db.SaveChangesAsync(ct);

        var jobs = sp.GetRequiredService<IDevelopmentJobs>();
        await jobs.RunTriggers(ct);
        // Вигадане переведення між двома проходами: працівник зразка переходить на штатну одиницю з іншою посадою в тому самому піддереві.
        var org = sp.GetRequiredService<OrgDbContext>();
        var subtree = await sp.GetRequiredService<IOrgDirectory>().GetSubtree(department, ct);
        var employments = await sp.GetRequiredService<IEmploymentFacts>().ListActiveEmployments(subtree, null, null, 50, ct);
        foreach (var e in employments)
        {
            var target = await org.StaffingUnits.AsNoTracking().Where(u => subtree.Contains(u.DepartmentId) && u.PositionId != e.PositionId).OrderBy(u => u.ExtRef)
                .FirstOrDefaultAsync(ct);
            if (target is null) continue;
            var row = await org.Employments.FirstAsync(x => x.Id == e.EmploymentId, ct);
            row.Update(row.PersonId, target.Id, row.Fte, row.StartDate, row.EndDate, row.Salary);
            await org.SaveChangesAsync(ct);
            break;
        }
        await jobs.RunTriggers(ct);
        await jobs.RunSync(ct);
    }

    /// <summary>
    /// Кадровий резерв (Local, зріз 2 розвитку): три ключові посади з штатних одиниць підрозділу зразка (одна без наступників) і чотири номінації з різною
    /// готовністю; обґрунтування вигадані й зашифровані. Знімок основного місця вже заповнено проходом SeedLearningRules: резервісти — не ті, хто обіймає
    /// посаду. Ідемпотентно: сід лише без ключових посад.
    /// </summary>
    private static async Task SeedReserve(IServiceProvider sp, Guid department, CancellationToken ct)
    {
        var toggles = sp.GetRequiredService<IFeatureToggles>();
        if (!await toggles.IsEnabled(DevelopmentFeatureKeys.Module, ct) || !await toggles.IsEnabled(DevelopmentFeatureKeys.Reserve, ct)) return;
        var db = sp.GetRequiredService<DevelopmentDbContext>();
        var subtree = await sp.GetRequiredService<IOrgDirectory>().GetSubtree(department, ct);
        if (await db.KeyPositions.AnyAsync(k => subtree.Contains(k.DepartmentId), ct)) return;
        var access = sp.GetRequiredService<AccessDbContext>();
        var admin = await access.Users.AsNoTracking().Where(u => u.KeycloakId == LearningAdminSubject).Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct);
        if (admin is null) return;
        var org = sp.GetRequiredService<OrgDbContext>();
        var pairs = await org.StaffingUnits.AsNoTracking().Where(u => subtree.Contains(u.DepartmentId)).Select(u => new { u.PositionId, u.DepartmentId }).Distinct()
            .OrderBy(u => u.DepartmentId).ThenBy(u => u.PositionId).Take(3).ToListAsync(ct);
        var employments = await sp.GetRequiredService<IEmploymentFacts>().ListActiveEmployments(subtree, null, null, 100, ct);
        if (pairs.Count < 3 || employments.Count < 4) return;
        var protector = sp.GetRequiredService<IFieldProtector>();
        var time = sp.GetRequiredService<TimeProvider>();
        var now = time.GetUtcNow();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);
        var keys = pairs.Select((p, i) => new KeyPosition(p.PositionId, p.DepartmentId, i == 2 ? "Вигадана посада без наступників" : null, admin.Value)).ToList();
        db.KeyPositions.AddRange(keys);
        var seen = await db.PlacementSeen.AsNoTracking().Where(p => employments.Select(e => e.PersonId).Contains(p.PersonId)).ToDictionaryAsync(p => p.PersonId, ct);
        // Чотири номінації на дві перші посади: різна готовність, одна з наставником і одна з переглядом, що наближається (видно вхідну дію).
        (int Key, string Readiness, int ReviewInDays)[] plan = [(0, ReserveReadiness.ReadyNow, 10), (0, ReserveReadiness.OneYear, 200), (1, ReserveReadiness.OverOneYear, 300), (1, ReserveReadiness.OneYear, -5)];
        var candidates = employments.Select(e => e.PersonId).Distinct().ToList();
        var used = new HashSet<(int, Guid)>();
        foreach (var (key, readiness, reviewIn) in plan)
        {
            var k = keys[key];
            var person = candidates.FirstOrDefault(p => !used.Contains((key, p)) && !(seen.TryGetValue(p, out var s) && s.PositionId == k.PositionId && s.DepartmentId == k.DepartmentId));
            if (person == Guid.Empty) continue;
            used.Add((key, person));
            candidates.Remove(person);
            candidates.Add(person);
            var id = Guid.CreateVersion7();
            Guid? mentor = key == 0 && readiness == ReserveReadiness.ReadyNow ? employments.Select(e => e.PersonId).FirstOrDefault(p => p != person) : null;
            var n = new Nomination(id, k.Id, person, employments.First(e => e.PersonId == person).DepartmentId, readiness, mentor,
                protector.Protect("Вигадане обґрунтування: стабільні результати й готовність до відповідальності.", $"develop.nomination:{id}:justification"), admin.Value,
                now, today.AddDays(-30), today.AddDays(reviewIn));
            db.Nominations.Add(n);
            db.NominationReviews.Add(new NominationReview(Guid.CreateVersion7(), id, today.AddDays(-30), readiness, "", admin.Value));
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Оцінка 360 на вигаданих даних (власник сесій — адміністратор навчання).</summary>
    private static async Task SeedAssessments(IServiceProvider sp, Guid department, CancellationToken ct)
    {
        var users = await sp.GetRequiredService<AccessDbContext>().Users.AsNoTracking().Where(u => u.KeycloakId == LearningAdminSubject || u.KeycloakId == EmployeeSubject)
            .Select(u => new { u.KeycloakId, u.Id, u.EmployeeId }).ToListAsync(ct);
        if (users.FirstOrDefault(u => u.KeycloakId == LearningAdminSubject) is { } admin)
            await AssessmentSeed.Run(sp, department, admin.Id, users.FirstOrDefault(u => u.KeycloakId == EmployeeSubject)?.EmployeeId, ct);
    }

    /// <summary>
    /// ІПР (Local, зріз 2 розвитку): активний вигаданий план резервіста з першої номінації сіду резерву — три цілі й дії всіх видів (курс — призначення
    /// <c>source = idp</c>, програма — запис <c>source = idp</c> або наявний запис, завдання, наставництво, проєкт; одне завдання виконано). Тексти вигадані
    /// й зашифровані. Ідемпотентно: сід лише без ІПР.
    /// </summary>
    private static async Task SeedPlans(IServiceProvider sp, CancellationToken ct)
    {
        var toggles = sp.GetRequiredService<IFeatureToggles>();
        if (!await toggles.IsEnabled(DevelopmentFeatureKeys.Module, ct) || !await toggles.IsEnabled(DevelopmentFeatureKeys.Idp, ct)) return;
        var db = sp.GetRequiredService<DevelopmentDbContext>();
        if (await db.Idps.AnyAsync(ct)) return;
        var access = sp.GetRequiredService<AccessDbContext>();
        var admin = await access.Users.AsNoTracking().Where(u => u.KeycloakId == LearningAdminSubject).Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct);
        var nomination = await db.Nominations.AsNoTracking().Where(n => n.Status == NominationStatuses.Active).OrderBy(n => n.Id).FirstOrDefaultAsync(ct);
        var course = await db.Courses.AsNoTracking().Where(c => c.Status == CourseStatuses.Active).OrderBy(c => c.Title).FirstOrDefaultAsync(ct);
        var program = await db.Programs.AsNoTracking().Where(p => p.Status == ProgramStatuses.Active).OrderBy(p => p.Title).FirstOrDefaultAsync(ct);
        if (admin is null || nomination is null || course is null || program is null) return;
        var time = sp.GetRequiredService<TimeProvider>();
        var now = time.GetUtcNow();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);
        var person = nomination.PersonId;
        var placement = (await sp.GetRequiredService<IEmploymentFacts>().GetMainPlacements([person], today, ct)).FirstOrDefault();
        if (placement is not { Active: true, DepartmentId: { } dept }) return;
        var user = await sp.GetRequiredService<IAccessDirectory>().FindUserByEmployee(person, ct);
        var protector = sp.GetRequiredService<IFieldProtector>();
        var idpId = Guid.CreateVersion7();
        var plan = new Idp(idpId, person, dept, nomination.Id, "План розвитку на рік (вигаданий)", today.AddDays(-30), today.AddMonths(11), admin.Value);
        db.Idps.Add(plan);
        string Protect(string table, Guid id, string text) => protector.Protect(text, $"develop.{table}:{id}:title");
        (string Goal, (string Kind, string? Title)[] Actions)[] goals =
        [
            ("Вигадана ціль: впевнено вести облік техніки", [(IdpActionKinds.Course, null), (IdpActionKinds.Task, "Вигадане завдання: скласти графік ТО на сезон")]),
            ("Вигадана ціль: передавати досвід новачкам", [(IdpActionKinds.Mentoring, "Вигадане наставництво: двоє новачків протягом сезону"), (IdpActionKinds.Program, null)]),
            ("Вигадана ціль: керувати невеликим проєктом", [(IdpActionKinds.Project, "Вигаданий проєкт: облік пального на дільниці")])
        ];
        IdpAction? firstTask = null;
        for (var gi = 0; gi < goals.Length; gi++)
        {
            var goalId = Guid.CreateVersion7();
            db.IdpGoals.Add(new IdpGoal(goalId, idpId, gi, Protect("idp_goal", goalId, goals[gi].Goal), today.AddMonths(6 + gi)));
            for (var ai = 0; ai < goals[gi].Actions.Length; ai++)
            {
                var (kind, title) = goals[gi].Actions[ai];
                var actionId = Guid.CreateVersion7();
                var action = new IdpAction(actionId, idpId, goalId, ai, kind, title is null ? "" : Protect("idp_action", actionId, title),
                    kind == IdpActionKinds.Course ? course.Id : null, kind == IdpActionKinds.Program ? program.Id : null, today.AddMonths(3));
                db.IdpActions.Add(action);
                if (kind == IdpActionKinds.Task) firstTask = action;
                if (kind == IdpActionKinds.Course)
                {
                    var existing = await db.Assignments.AsNoTracking().Where(a => a.PersonId == person && a.CourseId == course.Id
                        && (a.Status == AssignmentStatuses.Assigned || a.Status == AssignmentStatuses.InProgress)).Select(a => (Guid?)a.Id).FirstOrDefaultAsync(ct);
                    if (existing is { } aid) action.LinkAssignment(aid);
                    else
                    {
                        var a = Assignment.Create(Guid.CreateVersion7(), course.Id, person, placement.EmploymentId, dept, user, AssignmentKinds.Mandatory, AssignmentSources.Idp,
                            idpId.ToString(), admin, now, today.AddMonths(3), EnrolStatuses.NotNeeded);
                        db.Assignments.Add(a);
                        db.ReminderSteps.Add(new Hrm.Modules.Development.Domain.ReminderStep(a.Id, Hrm.Modules.Development.Domain.ReminderSteps.Assigned, ReminderStatuses.SkippedToggle, now));
                        action.LinkAssignment(a.Id);
                    }
                }
                if (kind == IdpActionKinds.Program)
                {
                    var existing = await db.Enrolments.AsNoTracking().Where(e => e.PersonId == person && e.ProgramId == program.Id && e.Status == EnrolmentStatuses.Active)
                        .Select(e => (Guid?)e.Id).FirstOrDefaultAsync(ct);
                    if (existing is { } eid) action.LinkEnrolment(eid);
                    else
                    {
                        var links = await db.ProgramCourses.AsNoTracking().Where(l => l.ProgramId == program.Id).OrderBy(l => l.Position).ToListAsync(ct);
                        var enrolment = new ProgramEnrolment(program.Id, person, dept, EnrolmentSources.Idp, idpId.ToString(), today, admin, links.Select(l => l.CourseId).ToArray(),
                            links.Where(l => l.Kind == AssignmentKinds.Mandatory).Select(l => l.CourseId).ToArray());
                        db.Enrolments.Add(enrolment);
                        var assigned = await db.Assignments.AsNoTracking().Where(a => a.PersonId == person && (a.Status == AssignmentStatuses.Assigned || a.Status == AssignmentStatuses.InProgress))
                            .Select(a => a.CourseId).ToListAsync(ct);
                        foreach (var l in links.Where(l => !assigned.Contains(l.CourseId) && l.CourseId != course.Id))
                        {
                            var a = Assignment.Create(Guid.CreateVersion7(), l.CourseId, person, placement.EmploymentId, dept, user, l.Kind, AssignmentSources.Program, program.Id.ToString(),
                                admin, now, today.AddDays(l.DueDays ?? 30), EnrolStatuses.NotNeeded, "", enrolment.Id);
                            db.Assignments.Add(a);
                            db.ReminderSteps.Add(new Hrm.Modules.Development.Domain.ReminderStep(a.Id, Hrm.Modules.Development.Domain.ReminderSteps.Assigned, ReminderStatuses.Program, now));
                        }
                        action.LinkEnrolment(enrolment.Id);
                    }
                }
            }
        }
        plan.Activate(now, today.AddMonths(3));
        firstTask?.CompleteByUser(admin.Value, today);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Один погоджений запит «навчання» (вигаданий): HR Admin передає його адміністратору навчання подією. Ідемпотентно.</summary>
    private static async Task SeedTrainingRequest(IServiceProvider sp, Guid department, CancellationToken ct)
    {
        var db = sp.GetRequiredService<HrAdminDbContext>();
        if (await db.Requests.AnyAsync(r => r.TypeCode == HrRequestTypes.Training && r.DepartmentId == department, ct)) return;
        var access = sp.GetRequiredService<AccessDbContext>();
        Task<Guid?> Id(string subject) => access.Users.AsNoTracking().Where(u => u.KeycloakId == subject).Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct);
        if (await Id(ManagerSubject) is not { } manager || await Id(HrSubject) is not { } hr) return;
        var type = await db.Types.AsNoTracking().FirstOrDefaultAsync(t => t.Code == HrRequestTypes.Training, ct);
        var departmentName = await sp.GetRequiredService<OrgDbContext>().Departments.AsNoTracking().Where(d => d.Id == department).Select(d => d.Name).FirstOrDefaultAsync(ct);
        var employments = await sp.GetRequiredService<IEmploymentFacts>().ListActiveEmployments(await sp.GetRequiredService<IOrgDirectory>().GetSubtree(department, ct), null, null, 1, ct);
        if (type is null || departmentName is null || employments.Count == 0) return;
        var subject = employments[0];
        var protector = sp.GetRequiredService<IFieldProtector>();
        var engine = sp.GetRequiredService<IProcessEngine>();
        var processes = sp.GetRequiredService<ProcessesDbContext>();
        var time = sp.GetRequiredService<TimeProvider>();
        var now = time.GetUtcNow();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);

        var r = HrRequest.NewDraft(type, manager, department, departmentName);
        var json = RequestForms.Canonical(new TrainingForm("Курс «Ефективні переговори» (вигаданий)", "Вигаданий тренінговий центр", "external", today.AddDays(14), today.AddDays(16), null, null));
        r.SetContent(protector.Protect(json, $"hradmin.hr_request:{r.Id}:payload"), department, departmentName, subject.PersonId, subject.EmploymentId, "", "", null);
        db.Requests.Add(r);
        await db.SaveChangesAsync(ct);
        r.Submit(now, today.AddDays(type.SlaDays), null);
        await db.SaveChangesAsync(ct);
        var started = await engine.Start(new ProcessStart(
            HrAdminProcess.KeyOf(type.Code), HrAdminProcess.SourceModule, r.Id, department, type.DecidePermission, manager, $"Погодити запит: {type.Name}",
            $"{HrRequestNumber.Format(r.Number)}: {departmentName}", $"/hr-requests/{r.Id}", r.DueOn,
            new Dictionary<string, string> { ["request_id"] = r.Id.ToString(), ["type"] = type.Code }), ct);
        r.ProcessStarted(started.RunId, started.Engine, type.Code, type.DecidePermission);
        await db.SaveChangesAsync(ct);
        var run = await processes.Runs.FirstAsync(x => x.Id == started.RunId, ct);
        run.Complete(ProcessOutcomes.Approved, hr, null, now);
        await processes.SaveChangesAsync(ct);
        var toggles = sp.GetRequiredService<IFeatureToggles>();
        var handover = type.Fulfilment == RequestFulfilment.Development && await toggles.IsEnabled("development", ct) && await toggles.IsEnabled("development.hr-requests", ct);
        r.ApplyOutcome(HrRequestOutcomes.Approved, hr, now, "", false, "", started.RunId, handover);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Відсутності сід-людей: один раз застосовує пакет заглушки (<c>Org:Absences:Adapter=stub</c>, джерело <c>Org:Absences:Source</c>), тож
    /// кабінет керівника має дані одразу; далі їх оновлює джоба AbsenceSyncJob. Вигадані дані, лише Local.
    /// </summary>
    private static async Task SeedAbsences(IServiceProvider sp, CancellationToken ct)
    {
        var db = sp.GetRequiredService<OrgDbContext>();
        var source = sp.GetRequiredService<IConfiguration>()["Org:Absences:Source"];
        if (string.IsNullOrEmpty(source) || await db.ImportRuns.AnyAsync(r => r.Source == source && r.Dataset == ImportRun.Datasets.Absences, ct)) return;
        await sp.GetRequiredService<IAbsenceJobs>().Sync(ct);
    }

    /// <summary>Вакансії й адаптація «Полтавського кластера»: автор заявок і керівник справ — «Керівник Тестовий», погоджує «Кадровик Тестовий».</summary>
    private static async Task SeedPoltavaWork(IServiceProvider sp, CancellationToken ct)
    {
        var access = sp.GetRequiredService<AccessDbContext>();
        Task<Guid?> Id(string subject) => access.Users.AsNoTracking().Where(u => u.KeycloakId == subject).Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct);
        if (await Id(ManagerSubject) is not { } manager || await Id(HrSubject) is not { } hr) return;
        var stand = !string.IsNullOrEmpty(sp.GetRequiredService<IConfiguration>()["StandSeed:Vacancies"]);
        // Демо-набір стенду: вигадані вакансії кластера теж (інакше в HRBP, чия область — кластер, «відкритих вакансій немає»). Блок охороняється сам.
        await PoltavaSeed.SeedWork(sp, manager, hr, await Id(MentorSubject), !stand || StandDemoSeed.Enabled(sp.GetRequiredService<IConfiguration>()), ct);
        // Психодіагностика кандидатів (зріз 2 психології): вигадані вакансії, заявки на «Перевірка психолога» й картки. На стенді — ні.
        if (!stand && await Id(PsychologistSubject) is { } psychologist)
            await PsychCandidatesSeed.Run(sp, manager, hr, await Id(RecruiterSubject), psychologist, ct);
    }

    /// <summary>Тестовий стенд (deploy/stand): реальні вакансії й публічні резюме, якщо задано StandSeed:Vacancies; області ролей на компанію стенду.</summary>
    private static async Task SeedStand(IServiceProvider sp, CancellationToken ct)
    {
        var access = sp.GetRequiredService<AccessDbContext>();
        Task<Guid?> Id(string subject) => access.Users.AsNoTracking().Where(u => u.KeycloakId == subject).Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct);
        if (await Id(RecruiterSubject) is not { } recruiter || await Id(ManagerSubject) is not { } manager || await Id(HrSubject) is not { } hr) return;
        // Другий керівник — лише в демо-наборі (StandSeed:Demo), інакше його ні створюємо, ні наділяємо областю.
        var managerB = StandDemoSeed.Enabled(sp.GetRequiredService<IConfiguration>()) ? await Id(ManagerBSubject) : null;
        if (await StandSeed.Run(sp, sp.GetRequiredService<IConfiguration>(), recruiter, manager, managerB, hr, ct) is not { } root) return;
        await EnsureImportRun(sp.GetRequiredService<OrgDbContext>(), StandSeed.Source, sp.GetRequiredService<TimeProvider>(), ct);
        var grants = new List<(Guid, string)> { (recruiter, "recruiter"), (manager, "hiring_manager") };
        if (managerB is { } secondManager) grants.Add((secondManager, "hiring_manager"));
        if (await Id(HrbpSubject) is { } hrbp) grants.Add((hrbp, "hrbp"));
        // Ролі з областю «піддерево зразка»: на стенді зразка немає, тож без цього в них порожні права.
        foreach (var (subject, role) in new[] { ("66666666-6666-4666-8666-666666666666", "it_admin"), ("77777777-7777-4777-8777-777777777777", "facilities"), (MilitaryLeadSubject, "military_lead"), (VeteranCoordinatorSubject, "veteran_coordinator") })
            if (await Id(subject) is { } user) grants.Add((user, role));
        await StandSeed.GrantScopes(access, root, grants, ct);
        // Демо-дані ролей (відділ, заявки двох керівників, черги навчання й ветеранів): лише додає, див. StandDemoSeed. Після видачі областей.
        if (managerB is { } second
            && await StandDemoSeed.Run(sp, root, new StandDemoSeed.Actors(recruiter, manager, second, hr, await Id(PsychologistSubject), await Id(VeteranCoordinatorSubject),
                await Id(VeteranLeadSubject), await Id(LearningAdminSubject), await Id(EmployeeSubject), await Id(CnbSubject), await Id(PayApproverSubject)), ct) is { } demo)
        {
            // Розділи, які на Local засіваються на зразку оргструктури (на стенді зразка немає): ті самі блоки на демо-відділі.
            // Кожен блок має власну охорону (за назвою чи підрозділом) і лише додає.
            var time = sp.GetRequiredService<TimeProvider>();
            await SeedOnboarding(sp.GetRequiredService<OnboardingDbContext>(), access, sp.GetRequiredService<OrgDbContext>(), demo, time, ct);
            await SeedOffboarding(sp.GetRequiredService<OnboardingDbContext>(), access, sp.GetRequiredService<OrgDbContext>(), demo, time, ct);
            await SeedHrRequests(sp, demo, ct);
            await SeedLearning(sp, demo, ct, runJobs: false);
            if (await Id(LearningAdminSubject) is { } learningAdmin) await StandDemoSeed.SeedTrainingEvent(sp, demo, learningAdmin, ct);
            await SeedReserve(sp, demo, ct);
            await SeedAssessments(sp, demo, ct);
            await SeedHrEvents(sp, demo, ct);
        }
        // Шапка кабінету показує дату імпорту за джерелами підрозділів: демо-джерело теж має запис про імпорт (лише коли демо-відділ є).
        if (managerB is not null) await EnsureImportRun(sp.GetRequiredService<OrgDbContext>(), StandDemoSeed.Source, sp.GetRequiredService<TimeProvider>(), ct);
    }

    /// <summary>Психолог і головний психолог (роль видає лише Psychology через Access Contracts) і кілька вільних слотів; без клієнтів і змісту.</summary>
    private static async Task SeedPsychology(IServiceProvider sp, CancellationToken ct)
    {
        var db = sp.GetRequiredService<PsychDbContext>();
        var roles = sp.GetRequiredService<IModuleRoleAssignments>();
        var people = new[] { (PsychLeadSubject, "Головний психолог Тестовий", StaffKinds.Lead, "psych_lead"), (PsychologistSubject, "Психолог Тестовий", StaffKinds.Psychologist, "psychologist") };
        Staff? psychologist = null;
        foreach (var (subject, name, kind, role) in people)
        {
            var userId = await roles.EnsureUser(subject, name, ct);
            var staff = await db.Staff.FirstOrDefaultAsync(s => s.UserId == userId, ct);
            if (staff is null)
            {
                staff = new Staff(userId, kind, name, null);
                db.Staff.Add(staff);
                await db.SaveChangesAsync(ct);
            }
            await roles.Set("Psychology", userId, role, true, ct);
            if (kind == StaffKinds.Psychologist) psychologist = staff;
        }
        if (psychologist is null || await db.Slots.AnyAsync(s => s.StaffId == psychologist.Id, ct)) return;
        var kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, kyiv).DateTime).AddDays(2);
        for (var i = 0; i < 5; i++, day = day.AddDays(1))
        {
            if (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) { i--; continue; }
            foreach (var hour in new[] { 10, 11, 14 })
            {
                var start = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(new TimeOnly(hour, 0)), kyiv), TimeSpan.Zero);
                db.Slots.Add(new Slot(psychologist.Id, start, start.AddMinutes(50), Formats.All));
            }
        }
        await db.SaveChangesAsync(ct);
    }

    private const string AgronomistTemplate = "Агроном";

    /// <summary>
    /// Шаблон «Агроном» для підрозділу зразка й дві справи з вигаданими даними: одна у «до виходу», друга — на випробувальному терміні.
    /// Робочий email другої справи збігається з користувачем newcomer@talent-os.local. Ідемпотентно (за назвою шаблону й ПІБ справи).
    /// </summary>
    private static async Task SeedOnboarding(
        OnboardingDbContext db, AccessDbContext access, OrgDbContext org, Guid department, TimeProvider time, CancellationToken ct)
    {
        if (await db.Templates.AnyAsync(t => t.Name == AgronomistTemplate, ct)) return;
        // Справи вже є (шаблон підрозділу створено іншим сідом) — нічого не робимо.
        if (await db.Cases.AnyAsync(c => c.NewcomerName == "Іваненко Тест Вигаданий" && c.DepartmentId == department, ct)) return;
        var departmentName = await org.Departments.AsNoTracking().Where(d => d.Id == department).Select(d => d.Name).FirstAsync(ct);
        var manager = await access.Users.AsNoTracking().Where(u => u.KeycloakId == "22222222-2222-4222-8222-222222222222").Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct);
        var mentor = await access.Users.AsNoTracking().Where(u => u.KeycloakId == "55555555-5555-4555-8555-555555555555").Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct);
        var itUser = await access.Users.AsNoTracking().Where(u => u.KeycloakId == "66666666-6666-4666-8666-666666666666").Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct);
        var newcomerCreated = await access.Users.AsNoTracking().Where(u => u.KeycloakId == "88888888-8888-4888-8888-888888888888")
            .Select(u => (DateTimeOffset?)u.CreatedAt).FirstOrDefaultAsync(ct);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);

        // Активний шаблон підрозділу без посади може бути лише один (ix_checklist_template_process_position_id_department_id): на стенді його вже
        // створює демо-сід (StandDemoSeed), тож беремо наявний і пунктів у нього не додаємо; задачі справ будуються з переліку нижче.
        var existingTemplate = await db.Templates.FirstOrDefaultAsync(t => t.Active && t.Process == TemplateProcesses.Onboarding && t.PositionId == null
                                                                           && t.DepartmentId == department, ct);
        var template = existingTemplate ?? new ChecklistTemplate(AgronomistTemplate, null, null, department, false);
        if (existingTemplate is null) db.Templates.Add(template);
        (string Phase, string Category, string Title, string Kind, string? Role, int? Offset, bool Approval, int? Step)[] items =
        [
            (Phases.Preboarding, Categories.HrDocument, "Внести фізособу й наказ у 1С (вручну)", AssigneeKinds.Role, "hr_admin", -3, false, 4),
            (Phases.Preboarding, Categories.Account, "Обліковий запис і пошта", AssigneeKinds.Role, "it_admin", -2, false, 6),
            (Phases.Preboarding, Categories.Equipment, "Планшет для польових обстежень", AssigneeKinds.Role, "it_admin", -2, false, 6),
            (Phases.Preboarding, Categories.Access, "Доступ до CRM і карт полів", AssigneeKinds.Role, "it_admin", -1, true, 6),
            (Phases.Preboarding, Categories.Workplace, "Робоче місце, пропуск, спецодяг і взуття", AssigneeKinds.Role, "facilities", -1, false, 6),
            (Phases.FirstDay, Categories.Meeting, "Знайомство з командою й виїзд на поле", AssigneeKinds.Mentor, null, 0, false, null),
            (Phases.Probation, Categories.Other, "План задач на випробувальний термін: 3–5 цілей", AssigneeKinds.Manager, null, 3, false, null)
        ];
        for (var i = 0; i < items.Length && existingTemplate is null; i++)
        {
            var it = items[i];
            db.Items.Add(new ChecklistItem(template.Id, it.Phase, it.Category, it.Title, null, it.Kind, it.Role, it.Offset, it.Approval, i + 1, it.Step));
        }
        await db.SaveChangesAsync(ct);

        var definitions = await db.CheckpointDefinitions.AsNoTracking().OrderBy(d => d.Day).ToListAsync(ct);
        foreach (var (fullName, start, workEmail, probation) in new[]
                 {
                     ("Іваненко Тест Вигаданий", today.AddDays(14), (string?)null, false),
                     ("Новачок Вигаданий", today.AddDays(-10), "newcomer@talent-os.local", true)
                 })
        {
            // Сід іде для двох підрозділів. Друга справа з тією самою поштою зробила б автоприв'язку неоднозначною, і новачок не побачив би плану.
            if (workEmail is not null && await db.Cases.AnyAsync(x => x.WorkEmail == workEmail, ct)) continue;
            var c = OnboardingCase.Create(CaseSources.Manual, null, null, null, fullName, null, department, departmentName, null, null,
                AgronomistTemplate, manager, template.Id, false);
            c.SetMentor(mentor);
            c.SetSchedule(start, new TimeOnly(9, 0), "м. Київ, вул. Тестова, 1 (вигадана адреса)", "Наставник Тестовий");
            c.SetProbationEnd(Deadlines.ProbationEnd(start, 90));
            if (workEmail is not null) c.SetWorkEmail(workEmail);
            db.Cases.Add(c);
            foreach (var (item, order) in items.Select((x, i) => (x, i + 1)))
            {
                var task = CaseTask.Create(c, null, item.Phase, item.Category, item.Title, null, item.Kind, item.Role, item.Offset, null, false, item.Approval, order, item.Step, today);
                // Пошту видав ІТ (до першого входу новачка): автоприв'язка за email можлива лише після закритої задачі «обліковий запис».
                // Сід заводить обліковий запис новачка заздалегідь, тож «видачу пошти» датуємо до його появи в HRM.
                if (workEmail is not null && item.Category == Categories.Account)
                    task.Complete(itUser ?? Guid.Empty, newcomerCreated?.AddMinutes(-1) ?? time.GetUtcNow(), null);
                db.Tasks.Add(task);
            }
            foreach (var d in definitions)
            {
                var due = Deadlines.CheckpointDue(start, d.Day);
                db.Checkpoints.Add(new Checkpoint(c.Id, d, d.Day, due, due <= today ? CheckpointStatuses.Due : CheckpointStatuses.Scheduled));
            }
            if (probation) c.StartProbation();
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Імпорт зразка (<c>ImportOrgCommand</c>) уже пише <c>org.import_run</c>; сід «Полтавського кластера» не імпортує, а стенд, піднятий до
    /// появи таблиці, має підрозділи без запису. Якщо підрозділи джерела є, а запису про імпорт немає, додаємо його.
    /// </summary>
    private static async Task EnsureImportRun(OrgDbContext db, string source, TimeProvider time, CancellationToken ct)
    {
        if (!await db.Departments.AnyAsync(d => d.Source == source, ct)
            || await db.ImportRuns.AnyAsync(r => r.Source == source && r.Dataset == ImportRun.Datasets.Structure, ct)) return;
        var now = time.GetUtcNow();
        db.ImportRuns.Add(new ImportRun(Guid.CreateVersion7(), source, now, now, 0, 0));
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Підрозділи потрібні для областей ролей, тож зразок оргструктури імпортується до видачі ролей.</summary>
    private static async Task ImportSample(IServiceProvider sp, CancellationToken ct)
    {
        if (await sp.GetRequiredService<OrgDbContext>().Departments.AnyAsync(d => d.Source == SampleSource, ct)) return;
        var path = FindSample();
        if (path is null) return;
        await using var stream = File.OpenRead(path);
        await sp.GetRequiredService<IDispatcher>().Send(new ImportOrgCommand(stream, SampleSource), ct);
    }

    private static string? FindSample()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "deploy", "local", "samples", "org-import.xlsx");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    /// <summary>Агент для ручної перевірки (curl, MCP-клієнт): dev-токен із appsettings.Local.json; усі типи, без вебхука.</summary>
    private static async Task SeedAgent(AiDbContext db, IConfigurationSection config, TimeProvider time, CancellationToken ct)
    {
        var token = config["Token"];
        if (!AgentTokens.LooksLike(token, AgentTokens.AgentPrefix)) return;
        var hash = AgentTokens.Hash(token!);
        List<string> types = ["recruiting.resume-parse", "recruiting.shortlist", "recruiting.interview-questions", "recruiting.interview-review"];
        if (await db.AgentClients.FirstOrDefaultAsync(c => c.TokenHash == hash, ct) is { } known)
        {
            // Стенд засіяли раніше, ніж з'явився новий тип: без цього агент його задач не бере.
            if (types.Any(t => !known.AllowedTypes.Contains(t)))
                db.Entry(known).Property(c => c.AllowedTypes).CurrentValue = [.. known.AllowedTypes.Union(types)];
        }
        else db.AgentClients.Add(new AgentClient(config["Name"] ?? "local-fake-agent", hash, AgentTokens.PrefixOf(token!), types, time.GetUtcNow().AddYears(1), null));
        await db.SaveChangesAsync(ct);
    }

    private static async Task SeedToggles(SettingsDbContext db, CancellationToken ct)
    {
        var rows = await db.FeatureToggles.ToDictionaryAsync(t => t.Key, ct);
        foreach (var f in ModuleCatalog.All.SelectMany(m => m.Features))
        {
            // Антивірус потребує окремого контейнера ClamAV (профіль antivirus): його вмикають свідомо.
            // Плинність у кабінеті керівника вимкнена за замовчуванням і в Local (вмикається свідомо після погодження показника).
            // AI BPMS у Local лише через клієнта-заглушку (Processes:Bpms:Client = Stub): без свідомого вмикання погодження ручне.
            // Telegram-бот ветеранського напряму не погоджено: у Local публікація в Telegram ручна, заглушку вмикають свідомо (Veterans:Telegram:Adapter = stub).
            // «Загальну винагороду» вмикають свідомо після відповіді на Q-365 (склад і тексти повідомлення працівнику).
            var enable = f.Key != FilesModule.AntivirusFeature.Key && f.Key != ManagerCabinetModule.TurnoverFeature.Key && f.Key != ProcessesFeatureKeys.Bpms
                && f.Key != Hrm.Modules.Veterans.Contracts.VeteransFeatureKeys.TelegramBot
                && f.Key != Hrm.Modules.Compensation.Contracts.CompensationFeatureKeys.Rewards;
            if (rows.TryGetValue(f.Key, out var row)) { if (enable) row.SetEnabled(true); }
            else db.FeatureToggles.Add(new FeatureToggle(f.Key, f.Ticket, f.Title, f.Purpose, enable));
        }
        await db.SaveChangesAsync(ct);
    }

    private static async Task SeedUsers(AccessDbContext db, Guid? salesRoot, Guid? poltavaRoot, bool demo, CancellationToken ct)
    {
        // Local-роль «Погоджувач окладів»: рішення по запитах про оклад (decide-pay) і читання запитів, без hradmin.hr-event.pay. Лише демо-дані, у прод не потрапляє.
        await db.Database.ExecuteSqlRawAsync(
            "insert into access.role (id, code, name, is_system, created_at) values (md5('access.role:pay_approver')::uuid, 'pay_approver', 'Погоджувач окладів (Local)', false, now()) on conflict (code) do nothing", ct);
        await db.Database.ExecuteSqlRawAsync(
            @"insert into access.role_permission (role_id, permission_code)
select r.id, g.code from access.role r
join (values ('pay_approver', 'hradmin.request.read'), ('pay_approver', 'hradmin.request.decide-pay'), ('pay_approver', 'notifications.read'), ('pay_approver', 'access.me.read')) as g(role, code) on g.role = r.code
on conflict do nothing", ct);
        var roles = await db.Roles.AsNoTracking().ToDictionaryAsync(r => r.Code, r => r.Id, ct);
        foreach (var seed in Users)
        {
            if (seed.Subject == ManagerBSubject && !demo) continue;
            var user = await db.Users.FirstOrDefaultAsync(u => u.KeycloakId == seed.Subject, ct);
            if (user is null)
            {
                user = new AccessUser(seed.Subject, seed.Name, null);
                db.Users.Add(user);
                await db.SaveChangesAsync(ct);
            }

            // Без підрозділів зразка область піддерева неможлива: роль не видається (запустіть сід після імпорту).
            var wanted = seed.Roles
                .Where(r => r.Scope != ScopeKind.Subtree || salesRoot is not null)
                .Select(r => (RoleId: roles[r.Role], r.Scope, Root: r.Scope == ScopeKind.Subtree ? salesRoot : null))
                .ToList();
            // HRBP: лише піддерево Полтавського кластера (а не зразок), щоб перемикач і погодження перевірялися на сід-даних кластера.
            if (seed.Subject == HrbpSubject)
                wanted = poltavaRoot is { } hrbpRoot ? [(roles["hrbp"], ScopeKind.Subtree, (Guid?)hrbpRoot)] : [];
            // Погоджувач окладів — як HRBP: лише Полтавський кластер, де «Керівник Тестовий» подає запити на зміну окладу.
            if (seed.Subject == PayApproverSubject)
                wanted = poltavaRoot is { } payRoot ? [(roles[PayApproverRole], ScopeKind.Subtree, (Guid?)payRoot)] : [];
            // «Керівник Тестовий» бачить у кабінеті два корені: зразок (продажі) і Полтавський кластер.
            if (seed.Subject == ManagerSubject && poltavaRoot is { } poltava)
                wanted.Add((roles["hiring_manager"], ScopeKind.Subtree, (Guid?)poltava));
            var existing = await db.RoleAssignments.Where(a => a.UserId == user.Id).ToListAsync(ct);
            db.RoleAssignments.RemoveRange(existing.Where(a => !wanted.Any(w => w.RoleId == a.RoleId && w.Scope == a.Scope && w.Root == a.RootDepartmentId)));
            foreach (var w in wanted.Where(w => !existing.Any(a => a.RoleId == w.RoleId && a.Scope == w.Scope && a.RootDepartmentId == w.Root)))
                db.RoleAssignments.Add(new RoleAssignment(user.Id, w.RoleId, w.Scope, w.Root));
        }
        await db.SaveChangesAsync(ct);
    }
}
