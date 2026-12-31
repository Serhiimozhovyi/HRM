using Hrm.Modules.Development.Application;
using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Development.Endpoints;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Modules;
using Hrm.Platform.Persistence;
using Hrm.Platform.Work;
using Microsoft.Extensions.Hosting;

namespace Hrm.Modules.Development;

/// <summary>
/// Розвиток персоналу (схема <c>develop</c>), зріз 1: каталог курсів, призначення й обов'язкове навчання з дедлайнами й нагадуваннями, факти проходження, порт
/// openLMS (ADR-0018) з імпортом файлу й заглушкою, навчання команди для керівника, погоджені запити HR на навчання. Зріз 2, PR 1: програми, правила
/// автопризначення й тригери з звірки знімка місця роботи з Org (ADR-0023). PR 2: кадровий резерв (ключові посади, наступники, перегляди готовності). PR 3: індивідуальні плани розвитку. Зріз 4: оціночні сесії й оцінка 360 (ADR-0029).
/// </summary>
public sealed class DevelopmentModule : ModuleBase
{
    public static readonly FeatureDefinition ModuleFeature = new(
        DevelopmentFeatureKeys.Module, "—", "Розвиток персоналу",
        "Вмикає модуль: каталог курсів, «Моє навчання», навчання команди, призначення, проходження, імпорт файлу LMS, вхідні дії, джоби development-* і плитку кабінету керівника. Вимкнено — ендпоінти повертають 404, вхідних немає, джоби нічого не роблять.");

    public static readonly FeatureDefinition HrRequestsFeature = new(
        DevelopmentFeatureKeys.HrRequests, "—", "Запити HR на навчання",
        "Вмикає передачу погоджених запитів виду «навчання» з HR Admin адміністратору навчання: екран запитів і вхідну дію. Потребує тоглів development і hr-requests. Вимкнено — запит виконує кадровик вручну.");

    public static readonly FeatureDefinition RemindersFeature = new(
        DevelopmentFeatureKeys.Reminders, "—", "Нагадування про навчання",
        "Вмикає листи й повідомлення працівникам (призначено курс, за 7 днів до дедлайну, прострочено) і тижневий дайджест керівникам. Вимкнено — призначення видно в HRM, листів немає.");

    public static readonly FeatureDefinition LmsSyncFeature = new(
        DevelopmentFeatureKeys.LmsSync, "—", "Синхронізація з LMS",
        "Вмикає джоби обміну через адаптер LMS з конфігурації (stub у Local і Testing): знімок каталогу, проходження й запис на курс. Не вмикається з адаптером manual чи moodle. Вимкнено — лишається імпорт файлу.");

    public static readonly FeatureDefinition RulesFeature = new(
        DevelopmentFeatureKeys.Rules, "—", "Програми й правила автопризначення",
        "Зріз 2: програми навчання, запис на програму, правила «прийом / переведення / керівник → курс або програма», події тригерів (звірка знімка місця роботи з Org, ADR-0023), застосування в development-sync і вхідна дія утриманого проходу. Потребує development. Вимкнено — ендпоінти 404, development-triggers лише оновлює знімок без подій, правила нічого не призначають.");

    public static readonly FeatureDefinition ReserveFeature = new(
        DevelopmentFeatureKeys.Reserve, "—", "Кадровий резерв",
        "Зріз 2: ключові посади, номінації наступників з готовністю, наставник (запис для HR), перегляди готовності, автозакриття номінацій у development-daily і вхідна дія перегляду. Резервісту й наставнику нічого не надсилається. Вимкнено — ендпоінти /reserve 404, вхідних немає, автозакриття не працює; дані лишаються.");

    public static readonly FeatureDefinition ReserveProposalsFeature = new(
        DevelopmentFeatureKeys.ReserveProposals, "—", "Пропозиції навчання для резерву й наставників",
        "Правила «людину внесено до кадрового резерву» і «людина стала наставником наступника» пропонують координатору курс або програму. Сам HRM нічого не призначає й людині не повідомляє. Потребує development.rules і development.reserve. Вимкнено — таких правил не створити, пропозицій немає, рішення лишаються.");

    public static readonly FeatureDefinition IdpFeature = new(
        DevelopmentFeatureKeys.Idp, "—", "Індивідуальні плани розвитку",
        "Зріз 2: ІПР працівника — цілі й дії (курс і програма через призначення, завдання, наставництво, проєкт), активація, ознайомлення працівника й повторне після змін, перегляди кожні 3 місяці з вхідною дією власнику, закриття з коментарем, «Мій план розвитку». Вимкнено — ендпоінти /idps і /me/idp 404, повідомлень і вхідних ІПР немає, development-daily ІПР не чіпає; дані лишаються.");

    public static readonly FeatureDefinition EventsFeature = new(
        DevelopmentFeatureKeys.Events, "—", "Обов'язкове навчання (ТЗ 8)",
        "Зріз 3: види обов'язкового навчання з періодичністю й охопленням, річна потреба, навчальні групи, статуси, нагадування, факт, інструктажі, щомісячний звіт і дашборд. Потребує development. Вимкнено — ендпоінти 404, джоби нічого не роблять; дані лишаються.");

    public static readonly FeatureDefinition AssessmentFeature = new(
        DevelopmentFeatureKeys.Assessment, "—", "Оцінка 360",
        "Зріз 4: моделі компетенцій, оціночні сесії, анкети оцінювачів (анонімні для колег і підлеглих), результати, висновок і показ працівнику. Потребує development. Вимкнено — ендпоінти 404, вхідних і повідомлень немає, збір не завершується автоматично; дані лишаються.");

    public static readonly FeatureDefinition RatingFeature = new(
        DevelopmentFeatureKeys.Rating, "—", "Оцінка навчання учасниками",
        "Присутній на заході оцінює його від 1 до 5 і може додати коментар; один раз HRM про це нагадує. Координатор навчання бачить кількість оцінок, а середнє й коментарі лише коли оцінок достатньо, без імен. Потребує development.events. Вимкнено — оцінювання немає, зібране лишається.");

    public override string Name => "Development";
    public override string Schema => "develop";
    public override Type DbContextType => typeof(DevelopmentDbContext);

    public override IReadOnlyList<FeatureDefinition> Features => [ModuleFeature, HrRequestsFeature, RemindersFeature, LmsSyncFeature, RulesFeature, ReserveFeature, ReserveProposalsFeature, IdpFeature, EventsFeature, AssessmentFeature, RatingFeature];

    public override IReadOnlyList<SettingDefinition> Settings =>
    [
        new(DevelopmentSettings.RatingWindowDays, "Навчання: скільки днів після проведення можна оцінити захід", SettingValueType.Int, "30", 1, 180, Permission: SettingDefinition.HrPolicyPermission),
        new(DevelopmentSettings.RatingReminderDays, "Навчання: через скільки днів після проведення нагадати оцінити захід", SettingValueType.Int, "1", 0, 30, Permission: SettingDefinition.HrPolicyPermission),
        new(DevelopmentSettings.RatingMinCount, "Навчання: від скількох оцінок показувати середнє й коментарі", SettingValueType.Int, "3", 3, 50, Permission: SettingDefinition.HrPolicyPermission)
    ];

    public override IReadOnlyList<Permission> Permissions =>
    [
        new(DevelopmentPermissionCodes.LearningSelf, "Моє навчання: власні призначення й проходження, кнопка «Почати» для рекомендованого курсу"),
        new(DevelopmentPermissionCodes.CatalogRead, "Каталог курсів (без персональних даних)"),
        new(DevelopmentPermissionCodes.TeamRead, "Навчання команди: призначення й проходження працівників області (кожен перегляд картки пишеться в журнал доступу)"),
        new(DevelopmentPermissionCodes.AssignTeam, "Рекомендувати курс працівникам своєї області (обов'язкові курси призначає лише адміністратор навчання)"),
        new(DevelopmentPermissionCodes.CatalogManage, "Курси HRM: створення, редагування, архівування; строк за замовчуванням і напрям курсів LMS"),
        new(DevelopmentPermissionCodes.AssignmentManage, "Призначення курсів (одиничні й масові), скасування, строки, ручне проходження, вивантаження списку"),
        new(DevelopmentPermissionCodes.CompletionRecord, "Ручне внесення проходження без призначення (зовнішнє навчання, очний тренінг)"),
        new(DevelopmentPermissionCodes.RequestHandle, "Погоджені запити HR на навчання: призначити курс або повернути кадровику"),
        new(DevelopmentPermissionCodes.LmsImport, "LMS: імпорт файлу каталогу й проходжень, вивантаження «очікує запису», журнал обмінів (лише область «все»)"),
        new(DevelopmentPermissionCodes.ProgramManage, "Програми навчання: створення, склад курсів, архів (запис на програму — з development.assignment.manage)"),
        new(DevelopmentPermissionCodes.RuleManage, "Правила автопризначення за кадровими подіями (фільтр — у межах області); проходи виявлення й рішення щодо утриманого проходу — лише область «все»"),
        new(DevelopmentPermissionCodes.ReserveRead, "Кадровий резерв на читання: наступники, де резервіст або ключова посада в області, без обґрунтування, переглядів і наставника; себе й наступників своєї посади не видно"),
        new(DevelopmentPermissionCodes.ReserveManage, "Ведення кадрового резерву в області ключової посади: ключові посади, номінації, обґрунтування, перегляди, наставник, закриття (кожне читання наступників — у журналі доступу)"),
        new(DevelopmentPermissionCodes.IdpManage, "ІПР працівників області: створення, цілі й дії, активація, позначення виконання, перегляди, закриття (картка плану — у журналі доступу); власного плану не бачить і не веде ніхто"),
        new(DevelopmentPermissionCodes.EventsRead, "Обов'язкове навчання: заходи (групи), наповнення й календар в області"),
        new(DevelopmentPermissionCodes.EventsManage, "Обов'язкове навчання: розрахунок потреби, створення, зміна, перенесення й скасування заходів, запис учасників"),
        new(DevelopmentPermissionCodes.EventsFact, "Обов'язкове навчання: фіксація факту заходу в області учасників"),
        new(DevelopmentPermissionCodes.EventsReport, "Обов'язкове навчання: щомісячний звіт і дашборд в області (кількості, без ПІБ)"),
        new(DevelopmentPermissionCodes.BriefingRecord, "Місцевий інструктаж: фіксація в своєму підрозділі й піддереві (поіменно; кількістю — лише люди, яких немає в системі)"),
        new(DevelopmentPermissionCodes.AssessmentManage, "Оціночні сесії: оцінювані області, оцінювачі, результати з коментарями, висновок, показ працівнику; моделі компетенцій — лише область «все». Власного оцінювання не бачить ніхто"),
        new(DevelopmentPermissionCodes.AssessmentRead, "Результати завершених оцінювань працівників області й висновок, без коментарів і переліку оцінювачів; без власного результату")
    ];

    public override void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddHrmDbContext<DevelopmentDbContext>(configuration, Schema);
        services.AddIntegrationEvents(typeof(LearningAssigned).Assembly);
        services.AddScoped<LearningCrypto>();
        services.AddScoped<LearningAccess>();
        services.AddScoped<LearningPeople>();
        services.AddScoped<AssignmentFactory>();
        services.AddScoped<CursorProtector>();
        services.AddScoped<LearningCatalog>();
        services.AddScoped<LearningAssignments>();
        services.AddScoped<LearningStats>();
        services.AddScoped<LearningViews>();
        services.AddScoped<LearningRequests>();
        services.AddScoped<LmsBatchApplier>();
        services.AddScoped<LmsPuller>();
        services.AddScoped<LmsAdmin>();
        services.AddScoped<DevelopmentWorker>();
        services.AddScoped<ProgramEnroller>();
        services.AddScoped<ProgramProgress>();
        services.AddScoped<LearningPrograms>();
        services.AddScoped<LearningRules>();
        services.AddScoped<TriggerDetector>();
        services.AddScoped<RuleApplier>();
        services.AddScoped<ReserveHoldings>();
        services.AddScoped<ReserveViewers>();
        services.AddScoped<LearningReserve>();
        services.AddScoped<ReserveProposals>();
        services.AddScoped<PlanProgress>();
        services.AddScoped<LearningPlans>();
        services.AddScoped<TrainingTypes>();
        services.AddScoped<NeedCalculator>();
        services.AddScoped<AnnualNeed>();
        services.AddScoped<TrainingEvents>();
        services.AddScoped<AssessmentModels>();
        services.AddScoped<AssessmentScores>();
        services.AddScoped<AssessmentCloser>();
        services.AddScoped<AssessmentSessions>();
        services.AddScoped<AssessmentAnswers>();
        services.AddScoped<AssessmentTeam>();
        services.AddScoped<AssessmentLatest>();
        services.AddScoped<TrainingEventWorker>();
        services.AddScoped<MyTrainingEvents>();
        services.AddScoped<TrainingFacts>();
        services.AddScoped<TrainingRatings>();
        services.AddScoped<Briefings>();
        services.AddScoped<TrainingStats>();
        services.AddScoped<TrainingDashboard>();
        services.AddScoped<MandatoryTraining>();
        services.AddScoped<MonthlyReports>();
        services.AddScoped<ILearningOverview, LearningOverview>();
        services.AddScoped<IReserveOverview, ReserveOverviewReader>();
        services.AddScoped<ILearningNoticeDirectory, LearningNoticeDirectory>();
        services.AddScoped<Hrm.Modules.Compensation.Contracts.ILearningYearSource, LearningYears>();
        services.AddScoped<ITrainingIntakeLookup, TrainingIntakeLookup>();
        services.AddScoped<CompletionReport>();
        services.AddScoped<IDevelopmentJobs, DevelopmentJobs>();
        services.AddScoped<IPendingActionSource, DevelopmentActionSource>();

        // Адаптер LMS за конфігурацією; заглушка не стартує поза Local/CI/Testing (LmsAdapterStartupCheck).
        switch (LmsAdapters.Adapter(configuration))
        {
            case LmsAdapters.Stub: services.AddScoped<ILmsGateway, StubLmsGateway>(); break;
            case LmsAdapters.Moodle: services.AddScoped<ILmsGateway, MoodleLmsGateway>(); break;
            default: services.AddScoped<ILmsGateway, ManualLmsGateway>(); break;
        }
        services.AddScoped<IFeatureGuard, LmsFeatureGuard>();
        services.AddHostedService<LmsAdapterStartupCheck>();
        services.AddHandlersFrom(typeof(DevelopmentModule).Assembly);
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints) => DevelopmentEndpoints.Map(endpoints);
}
