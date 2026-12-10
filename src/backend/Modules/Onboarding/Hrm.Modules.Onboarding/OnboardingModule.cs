using Hrm.Modules.Files.Contracts;
using Hrm.Modules.Onboarding.Application;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Onboarding.Endpoints;
using Hrm.Modules.Onboarding.Infrastructure;
using Hrm.Platform.Messaging;
using Hrm.Platform.Modules;
using Hrm.Platform.Persistence;
using Hrm.Platform.Work;

namespace Hrm.Modules.Onboarding;

public static class OnboardingPermissions
{
    public const string CaseRead = "onboarding.case.read";
    public const string CaseWrite = "onboarding.case.write";
    /// <summary>Повноваження кадровика: скасування, прив'язка, шаблон, керівник і наставник, паперовий режим, особистий email, кінець ВТ.</summary>
    public const string CaseManage = "onboarding.case.manage";
    public const string PlanEdit = "onboarding.plan.edit";
    public const string TaskApprove = "onboarding.task.approve";
    public const string TaskExecute = "onboarding.task.execute";
    public const string TaskComplete = "onboarding.task.complete";
    public const string FeedbackRead = "onboarding.feedback.read";
    public const string ProbationDecide = "onboarding.probation.decide";
    public const string ProbationAck = "onboarding.probation.ack";
    public const string TemplateRead = "onboarding.template.read";
    public const string TemplateManage = "onboarding.template.manage";
    public const string MyPlan = "onboarding.my-plan";
    public const string CheckpointRespond = "onboarding.checkpoint.respond";
}

/// <summary>
/// Onboarding (schema <c>onboard</c>): справа новачка від «найнято» до кінця випробувального терміну, чек-листи за посадою,
/// задачі з SLA, «Мій план», рішення керівника. Посилається на Recruiting, Org, Access, Files, CandidatePortal, Audit; на
/// Notifications не посилається: вона підписується на події Onboarding (TDD зрізу 4).
/// </summary>
public sealed class OnboardingModule : ModuleBase
{
    public static readonly FeatureDefinition ModuleFeature = new(
        OnboardingFeatureKeys.Module, "—", "Прийом і адаптація",
        "Вмикає модуль: справи новачків, плани, «Мої задачі», точки випробувального терміну, шаблони й джоби onboarding-daily. Вимкнено — ендпоінти повертають 404, джоби нічого не роблять.");

    public static readonly FeatureDefinition AutoCreateFeature = new(
        "onboarding.auto-create", "—", "Справа новачка з події «найнято»",
        "Вмикає автоматичне створення справи, коли рекрутер переводить заявку на етап «Найм». Вимкнено — справу створює кадровик вручну.");

    public static readonly FeatureDefinition WelcomeAutoSendFeature = new(
        "onboarding.welcome-auto-send", "—", "Автоматичний welcome-лист",
        "Вмикає автоматичну відправку welcome-листа новачку на особистий email, щойно кадровик заповнив дату, час, адресу й «хто зустріне». Вимкнено — кадровик надсилає лист кнопкою після перегляду.");

    public static readonly FeatureDefinition RemindersFeature = new(
        "onboarding.reminders", "—", "Нагадування й ескалації задач",
        "Вмикає джобу onboarding-reminders: нагадування виконавцю за N днів до строку, при простроченні, ескалацію до HRBP та нагадування про рішення по випробувальному терміну. Вимкнено — джоба нічого не робить.");

    public static readonly FeatureDefinition ProbationFeature = new(
        OnboardingFeatureKeys.Probation, "—", "Випробувальний термін: точки, анкети, рішення",
        "Вмикає контрольні точки, анкети працівника й керівника та рішення по випробувальному терміну (пройшов, продовжити, завершити достроково). Вимкнено — ці ендпоінти повертають 404, точки не змінюють статус.");

    public static readonly FeatureDefinition NewcomerCabinetFeature = new(
        "onboarding.newcomer-cabinet", "—", "«Мій план» новачка й наставника",
        "Вмикає ендпоінти «Мій план» і «Мої підопічні» та автоматичну прив'язку облікового запису новачка за підтвердженим робочим email. Вимкнено — вони повертають 404.");

    public static readonly FeatureDefinition RetentionFeature = new(
        "onboarding.retention", "—", "Ретенція скасованих справ",
        "Вмикає щоденну джобу onboarding-retention: знеособлює скасовані справи («не вийшов») старші за строк Settings onboarding.retention-days і видаляє файли їхніх задач. Завершені справи не чіпає. Вимкнено — джоба нічого не робить.");

    public override string Name => "Onboarding";
    public override string Schema => "onboard";
    public override Type DbContextType => typeof(OnboardingDbContext);

    public override IReadOnlyList<FeatureDefinition> Features =>
        [ModuleFeature, AutoCreateFeature, WelcomeAutoSendFeature, RemindersFeature, ProbationFeature, NewcomerCabinetFeature, RetentionFeature];

    public override IReadOnlyList<Permission> Permissions =>
    [
        new(OnboardingPermissions.CaseRead, "Перегляд справ новачків (прийом і адаптація)"),
        new(OnboardingPermissions.CaseWrite, "Дата виходу, адреса, «хто зустріне» й welcome-лист у справі новачка"),
        new(OnboardingPermissions.CaseManage, "Кадрові дії зі справою новачка: ручне створення, скасування, прив'язка облікового запису, шаблон, керівник і наставник, паперовий режим, особистий email, кінець випробувального терміну, скидання рішення"),
        new(OnboardingPermissions.PlanEdit, "Редагування плану адаптації конкретного новачка"),
        new(OnboardingPermissions.TaskApprove, "Погодження пунктів плану, що потребують погодження керівника"),
        new(OnboardingPermissions.TaskExecute, "Черга «Мої задачі» адаптації за ролями виконавця"),
        new(OnboardingPermissions.TaskComplete, "Позначка «виконано» власної задачі адаптації"),
        new(OnboardingPermissions.FeedbackRead, "Перегляд відповідей анкет і рішень по випробувальному терміну"),
        new(OnboardingPermissions.ProbationDecide, "Рішення керівника по випробувальному терміну"),
        new(OnboardingPermissions.ProbationAck, "Позначка кадровика «наказ оформлено»"),
        new(OnboardingPermissions.TemplateRead, "Перегляд шаблонів адаптації й матриці доступів"),
        new(OnboardingPermissions.TemplateManage, "Керування шаблонами адаптації"),
        new(OnboardingPermissions.MyPlan, "«Мій план» новачка й «Мої підопічні» наставника"),
        new(OnboardingPermissions.CheckpointRespond, "Анкети й зустрічі контрольних точок (респондент, наставник, керівник, кадровик для паперу)")
    ];

    public override void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddHrmDbContext<OnboardingDbContext>(configuration, Schema);
        services.AddIntegrationEvents(typeof(OnboardingCaseCreated).Assembly);
        services.AddScoped<CaseAccess>();
        services.AddScoped<CaseBuilder>();
        services.AddScoped<WelcomeSender>();
        services.AddScoped<CaseViews>();
        services.AddScoped<TemplateScope>();
        services.AddScoped<ExecutorScopes>();
        services.AddScoped<TaskAccess>();
        services.AddScoped<TaskMapper>();
        services.AddScoped<NewcomerLinker>();
        services.AddScoped<IFileAccessPolicy, TaskFileAccessPolicy>();
        // Вкладення до задач: лише pdf/doc/docx/jpg/png й обов'язкова антивірусна перевірка (поза Local і тестами).
        services.AddSingleton(new FileUploadRules(OnboardingFileOwner.Module, new HashSet<string> { "pdf", "doc", "docx", "jpg", "png" }, RequireScan: true));
        services.AddScoped<INewcomerContactDirectory, NewcomerContactDirectory>();
        services.AddScoped<IWelcomeLetterSource, WelcomeLetterSource>();
        services.AddScoped<IOnboardingJobs, OnboardingJobs>();
        services.AddScoped<IOnboardingOverview, OnboardingOverview>();
        services.AddScoped<IPendingActionSource, OnboardingActionSource>();
        services.AddHandlersFrom(typeof(OnboardingModule).Assembly);
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints) => OnboardingEndpoints.Map(endpoints);
}
