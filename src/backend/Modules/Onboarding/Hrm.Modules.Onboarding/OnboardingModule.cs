using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Files.Contracts;
using Hrm.Modules.Onboarding.Application;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Onboarding.Endpoints;
using Hrm.Modules.Onboarding.Infrastructure;
using Hrm.Modules.Recruiting.Contracts;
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
    /// <summary>Керівник пропонує зміни до шаблону свого підрозділу (Q-370); затверджує той, хто має <see cref="TemplateManage"/>.</summary>
    public const string TemplatePropose = "onboarding.template.propose";
    public const string MyPlan = "onboarding.my-plan";
    public const string CheckpointRespond = "onboarding.checkpoint.respond";
}

public static class OffboardingPermissions
{
    public const string CaseRead = OffboardingPermissionCodes.CaseRead;
    /// <summary>Кадрові дії зі справою звільнення: створення, останній день, причина, наказ, розрахунок, закриття, скасування.</summary>
    public const string CaseManage = "offboarding.case.manage";
    /// <summary>Код, підстава й коментар причини, коментар щодо повторного найму.</summary>
    public const string ReasonRead = "offboarding.reason.read";
    /// <summary>Індивідуальні відповіді анкет звільнення (HRBP підрозділу; кожен перегляд — у журнал доступу).</summary>
    public const string InterviewRead = "offboarding.interview.read";
    /// <summary>Заповнення анкет звільнення (працівник свою, керівник свою, HRBP — зі слів чи на папері).</summary>
    public const string InterviewRespond = "offboarding.interview.respond";
    public const string AnalyticsRead = "offboarding.analytics.read";
    /// <summary>«Мій вихід»: працівник бачить власний обхідний лист і анкету.</summary>
    public const string MyExit = "offboarding.my-exit";
    /// <summary>Звернення «маю намір звільнитися» працівників області (ADR-0041): лише HRBP; кожен перегляд — у журнал доступу.</summary>
    public const string IntentRead = "offboarding.intent.read";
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

    public static readonly FeatureDefinition AutomationExclusionFeature = new(
        "onboarding.automation-exclusion", "—", "Виключення новачка з автоматизації",
        "Кадровик може виключити новачка з автоматизації навчання й адаптації із зазначенням причини: нагадування йому й автопризначення курсів зупиняються, пункти плану лишаються. Якщо вимкнено, дії немає, а наявні виключення не діють.");

    public static readonly FeatureDefinition WorkplaceReminderFeature = new(
        "onboarding.workplace-reminder", "—", "Нагадування керівнику про робоче місце новачка",
        "Керівник отримує нагадування підготувати робоче місце за кілька днів до виходу новачка (Settings onboarding.workplace-remind-days). Працює разом із нагадуваннями адаптації. Якщо вимкнено, цього нагадування немає.");

    public static readonly FeatureDefinition RetentionFeature = new(
        "onboarding.retention", "—", "Ретенція скасованих справ",
        "Вмикає щоденну джобу onboarding-retention: знеособлює скасовані справи («не вийшов») старші за строк Settings onboarding.retention-days і видаляє файли їхніх задач. Завершені справи не чіпає. Вимкнено — джоба нічого не робить.");

    public static readonly FeatureDefinition OffboardingFeature = new(
        OnboardingFeatureKeys.Offboarding, "—", "Звільнення: обхідний лист і наказ",
        "Вмикає процес звільнення (другий вид справи модуля): справи, обхідні листи, підтвердження керівника, «Мій вихід», шаблони звільнення, джобу offboarding-daily. Вимкнено — ендпоінти звільнення повертають 404, джоба нічого не робить.");

    public static readonly FeatureDefinition ExitInterviewFeature = new(
        OnboardingFeatureKeys.ExitInterview, "—", "Анкета звільнення й аналітика причин",
        "Вмикає анкети звільнення (власна, зі слів і на папері, відмова), їх перегляд HRBP та агрегати причин із порогом малих груп. Вимкнено — ці ендпоінти повертають 404.");

    public static readonly FeatureDefinition DeactivateAccountFeature = new(
        OnboardingFeatureKeys.DeactivateAccount, "—", "Вимкнення облікового запису після останнього дня",
        "Вмикає автоматичне вимкнення облікового запису HRM наступного дня після останнього робочого дня о 00:15 за Києвом і ввімкнення назад, якщо останній день перенесли. Вимкнено — джоба лише міняє статус справи, обліковий запис не чіпає.");

    public static readonly FeatureDefinition OrgReconcileFeature = new(
        OnboardingFeatureKeys.OrgReconcile, "—", "Звірка дати звільнення з Org",
        "Вмикає знімок дати закінчення трудових відносин з Org у справі звільнення й вхідну дію кадровику, коли дата розходиться з останнім днем. HRM в Org нічого не пише. Вимкнено — звірки немає.");

    public static readonly FeatureDefinition TemplateProposalsFeature = new(
        "onboarding.template-proposals", "Q-370", "Пропозиції керівників до шаблонів адаптації",
        "Керівник пропонує зміни до плану адаптації для посад свого підрозділу, кадровик затверджує або відхиляє. Вимкнено — пропозицій немає, шаблони змінює лише кадровик.");

    public static readonly FeatureDefinition LeaveIntentFeature = new(
        OnboardingFeatureKeys.LeaveIntent, "БВ-8", "Звернення «маю намір звільнитися»",
        "Працівник може конфіденційно повідомити HR-партнера свого підрозділу, що думає про звільнення. Керівник і кадровик звернення не бачать. Вимкнено — форми й списку немає, подані звернення зберігаються у свій строк.");

    public override string Name => "Onboarding";
    public override string Schema => "onboard";
    public override Type DbContextType => typeof(OnboardingDbContext);

    public override IReadOnlyList<FeatureDefinition> Features =>
        [ModuleFeature, AutoCreateFeature, WelcomeAutoSendFeature, RemindersFeature, ProbationFeature, NewcomerCabinetFeature, AutomationExclusionFeature, WorkplaceReminderFeature, RetentionFeature,
         OffboardingFeature, ExitInterviewFeature, DeactivateAccountFeature, OrgReconcileFeature, LeaveIntentFeature, TemplateProposalsFeature];

    /// <summary>
    /// Налаштування звільнення й нагадувань, які адміністратор змінює через <c>POST /settings/batch</c>; межі — жорсткі. Політика кадрів
    /// (коментар до «повторний найм: ні», нагадування; поріг малих груп — спільний platform.analytics-min-group, модуль Settings) потребує <c>settings.setting.write</c> (кадровик), а не ІТ. Строки
    /// ретенції (<c>offboarding.*-retention-days</c>) тут свідомо немає: стирання необоротне, значення змінює лише міграція (Q-69).
    /// </summary>
    public override IReadOnlyList<SettingDefinition> Settings =>
    [
        new(OffboardingSettings.DeactivateAt, "Звільнення: час переходу «звільнено» й вимкнення доступу (Київ)", SettingValueType.Time, OffboardingSettings.DefaultDeactivateAt),
        new(OffboardingSettings.RehireCommentRequiredOnNo, "Звільнення: коментар обов'язковий, коли повторний найм «ні»", SettingValueType.Bool, "true", Permission: SettingDefinition.HrPolicyPermission),
        new(OffboardingSettings.RemindCooldownHours, "Звільнення: мінімальний інтервал між нагадуваннями виконавцям однієї справи, годин", SettingValueType.Int,
            OffboardingSettings.DefaultRemindCooldownHours.ToString(), OffboardingSettings.RemindCooldownMinHours, OffboardingSettings.RemindCooldownMaxHours,
            Permission: SettingDefinition.HrPolicyPermission),
        new("onboarding.remind-before-days", "Адаптація й звільнення: за скільки днів нагадувати про строк пункту", SettingValueType.Int, "2", 0, 30, Permission: SettingDefinition.HrPolicyPermission),
        new("onboarding.escalate-after-days", "Адаптація й звільнення: через скільки днів прострочення ескалювати до HRBP", SettingValueType.Int, "3", 1, 30, Permission: SettingDefinition.HrPolicyPermission),
        new(OnboardingSettings.WorkplaceRemindDays, "Адаптація: за скільки днів до виходу новачка нагадати керівнику підготувати робоче місце (0 означає не нагадувати)", SettingValueType.Int,
            OnboardingSettings.DefaultWorkplaceRemindDays.ToString(), 0, 30, Permission: SettingDefinition.HrPolicyPermission)
    ];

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
        new(OnboardingPermissions.TemplatePropose, "Пропозиції змін до шаблону адаптації свого підрозділу"),
        new(OnboardingPermissions.MyPlan, "«Мій план» новачка й «Мої підопічні» наставника"),
        new(OnboardingPermissions.CheckpointRespond, "Анкети й зустрічі контрольних точок (респондент, наставник, керівник, кадровик для паперу)"),
        new(OffboardingPermissions.CaseRead, "Перегляд справ звільнення (без коду причини й відповідей анкет)"),
        new(OffboardingPermissions.CaseManage, "Кадрові дії зі справою звільнення: створення, останній день, причина, наказ, розрахунок, закриття, скасування"),
        new(OffboardingPermissions.ReasonRead, "Код, підстава й коментар причини звільнення, коментар про повторний найм"),
        new(OffboardingPermissions.InterviewRead, "Індивідуальні відповіді анкет звільнення (кожен перегляд журналюється)"),
        new(OffboardingPermissions.InterviewRespond, "Заповнення анкет звільнення (власна, керівника, від імені працівника для HRBP)"),
        new(OffboardingPermissions.AnalyticsRead, "Агрегати причин звільнення й анкет з порогом малих груп"),
        new(OffboardingPermissions.MyExit, "«Мій вихід»: власний обхідний лист і анкета працівника, що звільняється"),
        new(OffboardingPermissions.IntentRead, "Конфіденційні звернення «маю намір звільнитися» працівників області (кожен перегляд журналюється)")
    ];

    public override void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddHrmDbContext<OnboardingDbContext>(configuration, Schema);
        services.AddIntegrationEvents(typeof(OnboardingCaseCreated).Assembly);
        services.AddScoped<CaseAccess>();
        services.AddScoped<LeaveIntents>();
        services.AddScoped<ILeaveIntentAudience>(sp => sp.GetRequiredService<LeaveIntents>());
        services.AddScoped<CaseBuilder>();
        services.AddScoped<WelcomeSender>();
        services.AddScoped<CaseViews>();
        services.AddScoped<TemplateScope>();
        services.AddScoped<TemplateProposals>();
        services.AddScoped<ExecutorScopes>();
        services.AddScoped<TaskAccess>();
        services.AddScoped<TaskMapper>();
        services.AddScoped<ExitAccess>();
        services.AddScoped<ExitBuilder>();
        services.AddScoped<ExitViews>();
        services.AddScoped<ExitInterviewWriter>();
        services.AddScoped<ExitCaseWorker>();
        services.AddScoped<IFileAccessPolicy, ExitTaskFileAccessPolicy>();
        services.AddScoped<ILeaverContactDirectory, LeaverContactDirectory>();
        services.AddScoped<NewcomerLinker>();
        services.AddScoped<IFileAccessPolicy, TaskFileAccessPolicy>();
        // Вкладення до задач: лише pdf/doc/docx/jpg/png й обов'язкова антивірусна перевірка (поза Local і тестами).
        services.AddSingleton(new FileUploadRules(OnboardingFileOwner.Module, new HashSet<string> { "pdf", "doc", "docx", "jpg", "png" }, RequireScan: true));
        services.AddScoped<INewcomerSource, NewcomerSource>();
        services.AddScoped<INewcomerContactDirectory, NewcomerContactDirectory>();
        services.AddScoped<IWelcomeLetterSource, WelcomeLetterSource>();
        services.AddScoped<IOnboardingJobs, OnboardingJobs>();
        services.AddScoped<IOnboardingOverview, OnboardingOverview>();
        // Звільнення для знімків HR-метрик (Reports): категорія й коди без ПІБ.
        services.AddScoped<IExitFacts, ExitFacts>();
        // Порт Recruiting (Q-72): посилання на справу звільнення колишнього працівника; Recruiting про Onboarding не знає.
        services.AddScoped<IExitCaseLinks, ExitCaseLinks>();
        services.AddScoped<IAutomationExclusions, AutomationExclusions>();
        services.AddScoped<IMentorAssignments, MentorAssignments>();
        services.AddScoped<IPendingActionSource, OnboardingActionSource>();
        // Порт HR Admin: hr-requests-sync перевіряє, чи стало погоджене звільнення справою (HR Admin про Onboarding не знає).
        services.AddScoped<Hrm.Modules.HrAdmin.Contracts.IDismissalCaseLookup, Hrm.Modules.Onboarding.Application.DismissalCaseLookup>();
        // Порт HR Admin: стрічка справ прийому й звільнення для кадрових подій (hr-events-sync, фаза feed; TDD «hr-events-orders», PR 4).
        services.AddScoped<Hrm.Modules.HrAdmin.Contracts.IHrEventSourceFeed, HrEventSourceFeed>();
        services.AddScoped<HrEventOwnership>();
        services.AddHandlersFrom(typeof(OnboardingModule).Assembly);
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints) => OnboardingEndpoints.Map(endpoints);
}
