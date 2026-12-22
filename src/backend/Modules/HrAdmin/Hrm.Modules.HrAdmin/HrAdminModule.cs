using Hrm.Modules.Files.Contracts;
using Hrm.Modules.HrAdmin.Application;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Endpoints;
using Hrm.Modules.HrAdmin.Infrastructure;
using Hrm.Platform.Messaging;
using Hrm.Platform.Modules;
using Hrm.Platform.Persistence;
using Hrm.Platform.Work;
using Hrm.Platform.Features;

namespace Hrm.Modules.HrAdmin;

/// <summary>
/// HR Admin (schema <c>hradmin</c>): запити керівника до HR (переведення, зміна окладу, надбавка, навчання, резерв, наставник, звільнення,
/// питання до HR). Погодження — через <c>IProcessEngine</c> (модуль Processes, ADR-0016); звільнення віддає справу в Onboarding подією.
/// </summary>
public sealed class HrAdminModule : ModuleBase
{
    public static readonly FeatureDefinition ModuleFeature = new(
        HrAdminFeatureKeys.Module, "—", "Запити керівника до HR",
        "Вмикає модуль запитів: чернетки, надсилання, погодження, виконання, коментарі й файли, вхідні дії, повідомлення й джоби hr-requests-sync та hr-requests-daily. Вимкнено — ендпоінти повертають 404, джоби нічого не роблять.");

    public static readonly FeatureDefinition PayFeature = new(
        HrAdminFeatureKeys.Pay, "—", "Запити про оклад, надбавку й переведення",
        "Вмикає види запитів з грошовими умовами: переведення, зміна окладу, надбавка. Вимкнено — ці види не пропонуються й не створюються.");

    public static readonly FeatureDefinition DismissalFeature = new(
        HrAdminFeatureKeys.Dismissal, "—", "Запит на звільнення",
        "Вмикає вид «Звільнення»: після погодження запит створює справу звільнення в Onboarding. Потребує тоглів onboarding і offboarding. Вимкнено — вид не пропонується.");


    public static readonly FeatureDefinition DeadlinesFeature = new(
        HrControlFeatureKeys.Deadlines, "—", "Кадрові строки",
        "Вмикає строки трудових відносин (договір, випробувальний термін, строкові умови, декрет): фазу джоби hr-deadlines-daily, задачі кадровику, повідомлення кадровику й керівнику, вхідні дії та екран «Строки і контроль даних». Вимкнено — ендпоінти повертають 404, джоба нічого не робить.");

    public static readonly FeatureDefinition DataCheckFeature = new(
        HrControlFeatureKeys.DataCheck, "—", "Нічна перевірка даних",
        "Вмикає нічну перевірку даних 1С (джоба hr-data-check-nightly), задачі за знахідками, ранковий дайджест, вхідні дії й запуск «Перевірити зараз». Вимкнено — перевірка не працює, ендпоінти повертають 404.");

    public static readonly FeatureDefinition MilitaryFeature = new(
        HrControlFeatureKeys.Military, "—", "Військовий облік",
        "Вмикає реєстр військового обліку, імпорт файлу, строки бронювання, облікові події, задачі військово-облікового столу й ендпоінти /military. Поза Local, CI і Testing вмикається лише з висновком юриста (HrAdmin:Military:Approval). Вимкнено — ендпоінти повертають 404, вхідні порожні.");

    public static readonly FeatureDefinition MilitarySyncFeature = new(
        HrControlFeatureKeys.MilitarySync, "—", "Синхронізація військового обліку",
        "Вмикає джобу hr-military-sync: знімок військового обліку через адаптер з конфігурації (stub у Local, CI і Testing). Потребує тоглу hr-military. Вимкнено — джоба нічого не робить, лишається ручний імпорт файлу.");

    public static readonly FeatureDefinition MilitaryManagerNoticeFeature = new(
        HrControlFeatureKeys.MilitaryManagerNotice, "—", "Повідомлення керівнику про бронювання",
        "Вмикає повідомлення керівнику за 14 днів до кінця строку бронювання й картку повідомлення (лише ПІБ, посада, підрозділ і дата). Потребує тоглу hr-military. Вимкнено — керівник нічого не отримує, ланцюжок для військово-облікового столу триває.");

    public static readonly FeatureDefinition PersonalDataReminderFeature = new(
        HrControlFeatureKeys.PersonalDataReminder, "—", "Нагадування про зміну облікових даних",
        "Раз на добу (джоба hr-deadlines-daily) нагадує працівникам повідомляти кадрову службу про зміну прізвища, адреси, сімейного стану й документів: після прийому й щороку в дату прийому. Повідомлення в застосунку й лист; без облікового запису — лист на робочу пошту. Вимкнено — нічого не надсилається.");

    public static readonly FeatureDefinition HrEventsFeature = new(
        HrEventFeatureKeys.Module, "—", "Кадрові події",
        "Вмикає журнал кадрових подій (прийом, переведення, зміна окладу, звільнення) з кроками обробки наказу «дані → 1С → DocNet → копія 1С»: ендпоінти /hr-events, ручні події, позначки кроків, вхідні дії, повідомлення й джобу hr-events-daily. Вимкнено — ендпоінти повертають 404, джоба нічого не робить, запити й справи працюють як раніше.");

    public override string Name => "HrAdmin";
    public override string Schema => "hradmin";
    public override Type DbContextType => typeof(HrAdminDbContext);

    public static readonly FeatureDefinition HrEventRequestsFeature = new(
        HrEventFeatureKeys.Requests, "—", "Кадрові події з запитів HR",
        "Погоджений запит на переведення чи зміну окладу відкриває кадрову подію в тій самій транзакції (ручне рішення, AI BPMS, звірка джобою); запит виконує подія, ручне «Виконано» — 409 use_hr_event; фаза requests джоби hr-events-sync відкриває події для погоджених раніше запитів. Потребує тоглу hr-events. Вимкнено — запити виконуються вручну, як до зрізу.");

    public static readonly FeatureDefinition HrEventReconcileFeature = new(
        HrEventFeatureKeys.Reconcile, "—", "Звірка кадрових подій з копією 1С",
        "Після імпорту Org і щоночі (джоба hr-events-nightly, 03:25) закриває крок «Зміна в копії 1С» прийому, переведення й звільнення, якщо копія 1С показує зміну з датою події; інша дата чи посада — позначка розбіжності й повідомлення кадровику без закриття. Потребує тоглу hr-events. Вимкнено — крок закривається лише вручну.");

    public static readonly FeatureDefinition HrEventOnboardingFeature = new(
        HrEventFeatureKeys.Onboarding, "—", "Кадрові події зі справ Onboarding",
        "Кожні 15 хвилин (джоба hr-events-sync, фаза feed) відкриває кадрові події прийому й звільнення зі справ Onboarding за 90 днів або приєднує справу до ручної події; «наказ оформлено» в справі закриває крок «Наказ у 1С», а наказ, внесений у події, ставить «наказ оформлено» в справі звільнення й закриває пункти кроків 4 і 5 справи адаптації; вхідні Onboarding про наказ і дату з Org для справи з подією не показуються. Потребує тоглу hr-events. Вимкнено — справи й вхідні Onboarding працюють як до зрізу.");

    public static readonly FeatureDefinition PayReviewFeature = new(
        HrAdminFeatureKeys.PayReview, "БВ-2", "Перевірка окладу C&B у переведенні",
        "Запит на переведення з новим окладом спершу перевіряє C&B, потім погоджує інша людина. Стосується запитів, надісланих після ввімкнення. Вимкнено — запит погоджують без цього кроку.");

    public static readonly FeatureDefinition SalaryCheckFeature = new(
        HrAdminFeatureKeys.SalaryCheck, "БВ-3", "Перевірка нового окладу",
        "У запиті на зміну окладу HR і C&B бачать, чи новий оклад у межах діапазону посади й чи вміститься він у бюджет ФОП підрозділу. Лише попередження: рішення не блокує. Діапазон потребує comp.salary, бюджет — comp.payroll. Вимкнено — перевірки не видно.");

    public static readonly FeatureDefinition AccessChangesFeature = new(
        HrEventFeatureKeys.AccessChanges, "БВ-2", "Зміна доступів після переведення",
        "Після реєстрації наказу про переведення ІТ отримує задачу змінити доступи працівника: сторінка «Зміна доступів», вхідна дія, стан у картці кадрової події. Потребує тоглу hr-events. Вимкнено — сторінка повертає 404, вхідної дії немає.");

    public override IReadOnlyList<SettingDefinition> Settings =>
    [
        new(HrEventSettings.AccessDays, "Кадрові події: скільки робочих днів має ІТ на зміну доступів після переведення", SettingValueType.Int,
            HrEventSettings.DefaultAccessDays.ToString(System.Globalization.CultureInfo.InvariantCulture), 0, 30, Permission: SettingDefinition.HrPolicyPermission)
    ];

    public override IReadOnlyList<FeatureDefinition> Features =>
    [
        ModuleFeature, PayFeature, DismissalFeature, DeadlinesFeature, DataCheckFeature, MilitaryFeature, MilitarySyncFeature, MilitaryManagerNoticeFeature, PersonalDataReminderFeature, HrEventsFeature,
        HrEventRequestsFeature, HrEventReconcileFeature, HrEventOnboardingFeature, PayReviewFeature, AccessChangesFeature, SalaryCheckFeature
    ];

    public override IReadOnlyList<Permission> Permissions =>
    [
        new(HrAdminPermissionCodes.RequestCreate, "Створення й надсилання запитів до HR щодо працівників своєї області"),
        new(HrAdminPermissionCodes.RequestRead, "Перегляд запитів до HR: власних і видимих за областю (запити з обмеженою видимістю — лише тим, хто їх вирішує чи виконує)"),
        new(HrAdminPermissionCodes.RequestHandle, "Виконання запитів до HR: взяти в роботу, позначити виконаним, внутрішні нотатки, скасування погодженого запиту"),
        new(HrAdminPermissionCodes.RequestDecide, "Рішення по запитах до HR загального виду (звільнення, питання до HR)"),
        new(HrAdminPermissionCodes.RequestDecidePay, "Рішення по запитах про оклад, надбавку й переведення"),
        new(HrAdminPermissionCodes.RequestDecideDevelopment, "Рішення по запитах про навчання, кадровий резерв і наставника"),
        new(HrControlPermissionCodes.DeadlineHandle, "Кадрові строки: перегляд строків області, задачі кадровику, резолюції"),
        new(HrControlPermissionCodes.DeadlineNotice, "Картка повідомлення про строк працівника підрозділу (для керівника-адресата)"),
        new(HrControlPermissionCodes.DataCheckHandle, "Нічна перевірка даних: задачі за знахідками кадрових даних області"),
        new(HrControlPermissionCodes.DataCheckPay, "Нічна перевірка даних: задачі за знахідками з окладами (C&B)"),
        new(HrControlPermissionCodes.DataCheckRun, "Запуск нічної перевірки даних вручну («Перевірити зараз»)"),
        new(HrControlPermissionCodes.MilitaryRead, "Військовий облік: реєстр, картки, журнал змін і плитки в області підрозділу (кожен перегляд пишеться в журнал доступу)"),
        new(HrControlPermissionCodes.MilitaryHandle, "Військовий облік: задачі військово-облікового столу, етапи й резолюції"),
        new(HrControlPermissionCodes.MilitaryImport, "Військовий облік: імпорт знімка з файлу й журнал обмінів з 1С (повний знімок джерела)"),
        new(HrControlPermissionCodes.MilitaryEscalation, "Військовий облік: повідомлення відповідальному за 7 днів до кінця строку й після нього"),
        new(HrEventPermissionCodes.Read, "Кадрові події: журнал, картка, історія й плитки в області підрозділу"),
        new(HrEventPermissionCodes.Handle, "Кадрові події: створення вручну, взяти, позначки кроків (наказ у 1С, DocNet, підтвердження) одиночно й пакетом, пропуск, повернення, скасування, пакети наказів і журнал обмінів"),
        new(HrEventPermissionCodes.Pay, "Кадрові події: новий оклад у пакеті наказу для 1С (кожне вивантаження з окладом пишеться в журнал доступу)")
    ];

    public override void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddHrmDbContext<HrAdminDbContext>(configuration, Schema);
        services.AddIntegrationEvents(typeof(HrRequestSubmitted).Assembly);
        services.AddScoped<RequestCrypto>();
        services.AddScoped<RequestAccess>();
        services.AddScoped<RequestAvailability>();
        services.AddScoped<SubjectResolver>();
        services.AddScoped<FormChecks>();
        services.AddScoped<RequestWorkflow>();
        services.AddScoped<RequestViews>();
        services.AddScoped<RequestJobWorker>();
        services.AddScoped<IFileAccessPolicy, HrRequestFileAccessPolicy>();
        // Вкладення: лише pdf/doc/docx/xlsx/jpg/png й обов'язкова антивірусна перевірка (поза Local і тестами).
        services.AddSingleton(new FileUploadRules(HrAdminFileOwner.Module, new HashSet<string> { "pdf", "doc", "docx", "xlsx", "jpg", "png" }, RequireScan: true));
        services.AddScoped<IHrRequestNoticeDirectory, HrRequestNoticeDirectory>();
        services.AddScoped<IHrTrainingRequests, HrTrainingRequests>();
        services.AddScoped<IHrRequestJobs, HrRequestJobs>();
        AddControl(services, configuration);
        AddHrEvents(services, configuration);
        services.AddScoped<IPendingActionSource, HrAdminActionSource>();
        services.AddHandlersFrom(typeof(HrAdminModule).Assembly);
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        HrRequestEndpoints.Map(endpoints);
        ControlEndpoints.Map(endpoints);
        HrEventEndpoints.Map(endpoints);
    }

    /// <summary>Кадрові події: журнал обробки наказу (TDD «hr-events-orders», ADR-0025).</summary>
    private static void AddHrEvents(IServiceCollection services, IConfiguration configuration)
    {
        // Порти 1С і DocNet (ADR-0025): manual завжди; заглушка — лише з HrAdmin:HrEvents:AllowStub=true, а HrEventAdapterStartupCheck не дає хосту
        // стартувати з нею поза Local/CI/Testing і зі зарезервованими onec/docnet.
        services.AddScoped<IOneCWriter, ManualOneCWriter>();
        services.AddScoped<IDocNetGateway, ManualDocNetGateway>();
        if (HrEventAdapters.AllowStubFlag(configuration))
        {
            services.AddSingleton<HrEventStubLedger>();
            services.AddScoped<IOneCWriter, StubOneCWriter>();
            services.AddScoped<IDocNetGateway, StubDocNetGateway>();
        }
        services.AddScoped<HrEventAdapterSet>();
        services.AddScoped<IFeatureGuard, HrEventFeatureGuard>();
        services.AddHostedService<HrEventAdapterStartupCheck>();
        services.AddScoped<HrEventPackageBuilder>();
        services.AddScoped<HrEventPackages>();
        services.AddScoped<HrEventAccess>();
        services.AddScoped<HrEventCrypto>();
        services.AddScoped<HrEventService>();
        services.AddScoped<HrEventLookup>();
        services.AddScoped<AccessChanges>();
        services.AddScoped<HrEventWorker>();
        services.AddScoped<HrEventChecker>();
        services.AddScoped<HrEventOpener>();
        services.AddScoped<HrEventRequestLink>();
        services.AddScoped<HrEventJobs>();
        services.AddScoped<IHrEventJobs>(sp => sp.GetRequiredService<HrEventJobs>());
        services.AddScoped<IHrEventNoticeDirectory, HrEventNoticeDirectory>();
        // Стрічка Onboarding (PR 4): IHrEventSourceFeed реалізує Onboarding; HR Admin бере її з DI як IEnumerable (немає — фаза feed пише feed_unavailable).
        services.AddScoped<HrEventFeedWorker>();
        services.AddScoped<IHrEventLinks, HrEventLinks>();
    }

    /// <summary>Кадрові строки, військовий облік і нічна перевірка даних (TDD «hr-deadlines-military», ADR-0017).</summary>
    private static void AddControl(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<MilitaryCrypto>();
        services.AddScoped<ControlAccess>();
        services.AddScoped<ControlRecipients>();
        services.AddScoped<MilitaryBatchApplier>();
        services.AddScoped<MilitaryViews>();
        services.AddScoped<ControlTaskService>();
        services.AddScoped<ControlViews>();
        services.AddScoped<DeadlineJobs>();
        services.AddScoped<DeadlineWorker>();
        services.AddScoped<DataCheckJobs>();
        services.AddScoped<DataRuleWorker>();
        services.AddScoped<RetentionJobs>();
        services.AddScoped<MilitarySyncJob>();
        services.AddScoped<IHrControlJobs, HrControlJobs>();
        services.AddScoped<IHrControlNoticeDirectory, HrControlNoticeDirectory>();
        services.AddScoped<IFeatureGuard, MilitaryFeatureGuard>();
        services.AddSingleton<MilitaryApproval>();
        services.AddScoped<MilitaryGate>();
        // Стрічка статусу служби для Veterans (ADR-0020): єдиний споживач — Veterans (архітектурний тест).
        services.AddScoped<Hrm.Modules.HrAdmin.Contracts.VeteransFeed.IMilitaryServiceFeed, MilitaryServiceFeed>();
        // Лічильники за підприємствами для знімків HR-метрик (Reports, ADR-0017): лише агрегати з журналом доступу.
        services.AddScoped<Hrm.Modules.HrAdmin.Contracts.Metrics.IMilitaryAggregates, MilitaryAggregates>();
        // Заглушка реєструється лише за конфігурацією stub, а MilitaryAdapterStartupCheck не дає запуститися з нею поза Local/CI/Testing.
        if (MilitarySourceSettings.Adapter(configuration) == MilitaryAdapters.Stub) services.AddScoped<IMilitarySource, StubMilitarySource>();
        services.AddHostedService<MilitaryAdapterStartupCheck>();
    }
}
