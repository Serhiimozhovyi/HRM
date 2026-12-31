using Microsoft.Extensions.DependencyInjection.Extensions;
using Hrm.Modules.Files.Contracts;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Modules.Recruiting.Endpoints;
using Hrm.Modules.Recruiting.Infrastructure;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Modules;
using Hrm.Platform.Persistence;
using Hrm.Platform.Work;

namespace Hrm.Modules.Recruiting;

public static class RecruitingPermissions
{
    public const string RequisitionRead = "recruiting.requisition.read";
    public const string RequisitionCreate = "recruiting.requisition.create";
    public const string RequisitionSubmit = "recruiting.requisition.submit";
    public const string RequisitionApprove = "recruiting.requisition.approve";
    public const string VacancyRead = "recruiting.vacancy.read";
    public const string CandidateRead = "recruiting.candidate.read";
    public const string CandidateWrite = "recruiting.candidate.write";
    public const string CandidateMerge = "recruiting.candidate.merge";
    public const string ApplicationMove = "recruiting.application.move";
    public const string ScorecardWrite = "recruiting.scorecard.write";
    public const string DecisionWrite = "recruiting.decision.write";
    public const string PublicationWrite = "recruiting.publication.write";
    public const string SecurityCheckWrite = "recruiting.security-check.write";
    public const string AiRequest = "recruiting.ai.request";
    public const string ShortlistWrite = "recruiting.shortlist.write";
    public const string InterviewQuestionsWrite = "recruiting.interview-questions.write";

    // Офер (TDD offer-approval). approve — крок керівника вакансії, approve_salary — C&B, approve_hrbp — HRBP (за правилом підрозділу).
    public const string OfferRead = "recruiting.offer.read";
    public const string OfferWrite = "recruiting.offer.write";
    public const string OfferApprove = "recruiting.offer.approve";
    public const string OfferApproveSalary = "recruiting.offer.approve_salary";
    public const string OfferApproveHrbp = "recruiting.offer.approve_hrbp";

    /// <summary>Внести в чернетку оферу лише оклад (Q-340): C&amp;B, разом із <c>org.salary.read</c> на підрозділ.</summary>
    public const string OfferSalary = "recruiting.offer.salary";

    /// <summary>
    /// Висновок психолога в карті найму, перехід на офер чи найм заявки з переданою карткою, прийняття відповідальності (разом із
    /// <see cref="DecisionWrite"/>). Ізольований (ADR-0024): ролі отримують його лише міграцією, не в редакторі матриці.
    /// </summary>
    public const string PsychConclusionRead = "recruiting.psych-conclusion.read";
}

/// <summary>Еталонний модуль: нові модулі копіюють його структуру.</summary>
public sealed class RecruitingModule : ModuleBase
{
    public static readonly FeatureDefinition RequisitionsFeature = new(
        RecruitingFeatureKeys.Requisitions, "—", "Заявки на підбір",
        "Вмикає заявки на підбір і вакансії (створення зі штатної одиниці, подання, погодження). Вимкнено — ендпоінти повертають 404.");

    public static readonly FeatureDefinition CandidatesFeature = new(
        RecruitingFeatureKeys.Candidates, "—", "Кандидати й воронка",
        "Вмикає кандидатів, заявки на вакансії, воронку з SLA, карту найму, публікації та денні джоби recruiting-sla і vacancy-age. Вимкнено — ендпоінти повертають 404, джоби нічого не роблять.");

    public static readonly FeatureDefinition BulkFeature = new(
        "recruiting.bulk", "—", "Масові дії над кандидатами",
        "Вмикає масові дії списку кандидатів: додати на вакансію, перевести на етап, перевести в кадровий резерв (за списком id чи умовою фільтра, до recruiting.bulk-max записів). Ризикована операція: вмикаємо після перевірки на стенді. Вимкнено — ендпоінти 404.");

    public static readonly FeatureDefinition LettersFeature = new(
        "recruiting.letters", "—", "Листи кандидатам",
        "Вмикає автоматичні листи кандидату на переході етапу воронки й перегляд листа. Вимкнено — листи не ставляться в чергу.");

    public static readonly FeatureDefinition AiResumeParseFeature = new(
        "recruiting.ai.resume-parse", "—", "AI: розбір резюме",
        "Вмикає задачу AI «розібрати резюме» (кнопка в картці кандидата). Обробляє ПД кандидата: поза Local потребує висновку юриста (AiTasks:CandidatePersonalData). Вимкнено — кнопки немає, ендпоінти 404; профіль заповнюється вручну.");

    public static readonly FeatureDefinition AiShortlistFeature = new(
        "recruiting.ai.shortlist", "—", "AI: short list",
        "Вмикає задачу AI «short list» на дошці вакансії (рейтинг кандидатів із профілем). Обробляє ПД кандидатів: поза Local потребує висновку юриста. Вимкнено — кнопки немає; позначка short list ставиться вручну.");

    public static readonly FeatureDefinition AiInterviewQuestionsFeature = new(
        "recruiting.ai.interview-questions", "—", "AI: питання до інтерв'ю",
        "Вмикає задачу AI «питання до інтерв'ю» за вакансією і за заявкою кандидата. Питання за вакансією ПД не містять; за заявкою — потребують висновку юриста поза Local. Вимкнено — набір питань редагується вручну.");

    public static readonly FeatureDefinition OfferFeature = new(
        RecruitingFeatureKeys.Offer, "—", "Офер кандидату",
        "Вмикає офер як окремий документ за заявкою кандидата: умови з версіями (посада, дата виходу, оклад, випробувальний строк, умови), погодження, лист кандидату й відповідь. Перевести на «Прийнятий» можна лише з прийнятим офером (вимикається для вакансії), а лист етапу «Офер» замінює лист погодженого оферу. Вимкнено — ендпоінти оферу 404, етапи працюють як раніше.");

    public static readonly FeatureDefinition FormerEmployeeFeature = new(
        RecruitingFeatureKeys.FormerEmployee, "Q-72", "Колишній працівник серед кандидатів",
        "Показує в картці кандидата, що він раніше працював у компанії (точний збіг email з копією 1С), без причини звільнення й рекомендації: рекрутер звертається до HRBP, а HRBP бачить посилання на справу звільнення. Кожен показ — у журналі доступу. Вимкнено до відповіді HR і юриста — ендпоінт 404.");

    public static readonly FeatureDefinition InterviewsFeature = new(
        RecruitingFeatureKeys.Interviews, "—", "Співбесіди",
        "Вмикає планування співбесід: вільні слоти за зайнятістю учасників і відсутностями, перенесення, скасування, файл календаря, запрошення й нагадування (джоба recruiting-interviews). Листи кандидату — лише разом із recruiting.letters. Вимкнено — ендпоінти 404, нагадувань немає.");

    public static readonly FeatureDefinition OutlookFeature = new(
        RecruitingFeatureKeys.Outlook, "БВ-14", "Співбесіди в Outlook",
        "Вільні слоти враховують зайнятість учасників в Outlook, а призначена співбесіда стає зустріччю в календарі з посиланням Teams. Потребує recruiting.interviews і підключеного адаптера (Recruiting:Calendar:Adapter). Вимкнено — зайнятість лише з HRM, посилання вставляють вручну.");

    public static readonly FeatureDefinition InterviewRecordingFeature = new(
        RecruitingFeatureKeys.InterviewRecording, "БВ-12", "Запис співбесід",
        "Вмикає згоду кандидата на запис, файл або запис із Teams, розшифровку й строк зберігання (Settings recruiting.recording-retention-days). Без внесеної згоди запис додати не можна. Потребує recruiting.interviews. Вимкнено — ендпоінти 404, записи недоступні, але джоба recruiting-recordings далі стирає їх після строку.");

    public static readonly FeatureDefinition AiInterviewReviewFeature = new(
        "recruiting.ai.interview-review", "БВ-12", "AI: огляд співбесіди",
        "Вмикає задачу AI «огляд співбесіди» за розшифровкою (без імен): що підтвердилося, що уточнити. Балів і рішень немає. Обробляє ПД кандидата: поза Local потребує висновку юриста. Потребує recruiting.interview-recording. Вимкнено — кнопки немає.");

    public static readonly FeatureDefinition JobBoardsFeature = new(
        RecruitingFeatureKeys.JobBoards, "БВ-6", "Автопублікація вакансій",
        "HRM сама публікує вакансію на підключених сайтах, оновлює стан оголошень і знімає їх, коли вакансію закрито (джоба recruiting-job-boards). Потребує хоча б одного підключеного сайту (Recruiting:JobBoards:Sites). Вимкнено — рекрутер публікує сам і вносить посилання; уже опубліковані оголошення знімаються далі.");

    public static readonly FeatureDefinition StageSettingsFeature = new(
        "recruiting.stage-settings", "БВ-10", "Налаштування етапів воронки",
        "Вмикає сторінку, де HR-адміністратор змінює назви, строки, листи й порядок етапів, додає власні етапи та вимикає зайві. Вимкнено — ендпоінти налаштування 404, збережені етапи діють далі.");

    public override string Name => "Recruiting";
    public override string Schema => "recruit";
    public override Type DbContextType => typeof(RecruitingDbContext);
    public override IReadOnlyList<FeatureDefinition> Features =>
        [RequisitionsFeature, CandidatesFeature, BulkFeature, LettersFeature, InterviewsFeature, OutlookFeature, InterviewRecordingFeature, JobBoardsFeature, StageSettingsFeature, AiResumeParseFeature, AiShortlistFeature, AiInterviewQuestionsFeature, AiInterviewReviewFeature, OfferFeature, FormerEmployeeFeature];

    /// <summary>Налаштування, які адміністратор змінює через <c>POST /settings/batch</c>; <c>recruiting.bulk-max</c> не більше 500 (верхня межа масових дій).</summary>
    public override IReadOnlyList<SettingDefinition> Settings =>
    [
        new("recruiting.bulk-max", "Найм: максимум записів у масовій дії", SettingValueType.Int, "500", 1, 500),
        new("recruiting.views-max-per-user", "Найм: максимум збережених видів списку кандидатів на користувача", SettingValueType.Int, "30", 1, 100),
        new(RecruitingActionSource.OfferApprovalDays, "Найм: строк погодження оферу, днів", SettingValueType.Int, "2", 0, 30, Permission: SettingDefinition.HrPolicyPermission),
        new(Application.InterviewSettings.DayStart, "Найм: початок робочого дня для слотів співбесід, година", SettingValueType.Int, "9", 0, 23, Permission: SettingDefinition.HrPolicyPermission),
        new(Application.InterviewSettings.DayEnd, "Найм: кінець робочого дня для слотів співбесід, година", SettingValueType.Int, "18", 1, 24, Permission: SettingDefinition.HrPolicyPermission),
        new(Application.InterviewSettings.ReminderHours, "Найм: за скільки годин нагадувати про співбесіду", SettingValueType.Int, "24", 1, 168, Permission: SettingDefinition.HrPolicyPermission),
        new(Application.JobBoardSettings.AutoSites, "Найм: сайти, куди нова вакансія публікується одразу після погодження (коди через кому, порожньо — вручну)", SettingValueType.Text, "", MaxLength: 200, Permission: SettingDefinition.HrPolicyPermission)
    ];

    public override IReadOnlyList<Permission> Permissions =>
    [
        new(RecruitingPermissions.RequisitionRead, "Перегляд заявок на підбір"),
        new(RecruitingPermissions.RequisitionCreate, "Створення заявок на підбір"),
        new(RecruitingPermissions.RequisitionSubmit, "Подання заявок на підбір"),
        new(RecruitingPermissions.RequisitionApprove, "Погодження й відхилення заявок на підбір"),
        new(RecruitingPermissions.VacancyRead, "Перегляд вакансій"),
        new(RecruitingPermissions.CandidateRead, "Перегляд кандидатів, дошки вакансії й карти найму"),
        new(RecruitingPermissions.CandidateWrite, "Додавання кандидатів, їхніх файлів і заявок на вакансії"),
        new(RecruitingPermissions.CandidateMerge, "Об'єднання дублікатів кандидатів"),
        new(RecruitingPermissions.ApplicationMove, "Переміщення кандидатів між етапами воронки"),
        new(RecruitingPermissions.ScorecardWrite, "Оцінки інтерв'юера й коментарі в карті найму"),
        new(RecruitingPermissions.DecisionWrite, "Рішення керівника за кандидатом"),
        new(RecruitingPermissions.PublicationWrite, "Публікація вакансії на сайтах і посилання на оголошення"),
        new(RecruitingPermissions.SecurityCheckWrite, "Висновок служби безпеки за заявкою кандидата"),
        new(RecruitingPermissions.AiRequest, "Запуск AI-задач рекрутингу (розбір резюме, short list, питання до інтерв'ю)"),
        new(RecruitingPermissions.ShortlistWrite, "Позначка short list на заявці кандидата"),
        new(RecruitingPermissions.InterviewQuestionsWrite, "Набір питань до інтерв'ю й критеріїв оцінки"),
        new(RecruitingPermissions.OfferRead, "Перегляд оферу кандидату (оклад — лише з org.salary.read)"),
        new(RecruitingPermissions.OfferWrite, "Створення й редагування чернетки оферу, подання на погодження, скасування оферу"),
        new(RecruitingPermissions.OfferApprove, "Погодження оферу керівником найму (лише його вакансії)"),
        new(RecruitingPermissions.OfferApproveSalary, "Погодження окладу в офері (C&B)"),
        new(RecruitingPermissions.OfferApproveHrbp, "Погодження оферу HRBP (якщо ввімкнено для підрозділу)"),
        new(RecruitingPermissions.OfferSalary, "Внесення окладу в чернетку оферу (лише оклад, з org.salary.read)"),
        new(RecruitingPermissions.PsychConclusionRead, "Висновок психолога про кандидата в карті найму й прийняття відповідальності за «умовно рекомендовано»",
            Isolated: true, GrantedWithRole: true)
    ];

    public override void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddHrmDbContext<RecruitingDbContext>(configuration, Schema);
        services.AddIntegrationEvents(typeof(Contracts.RequisitionSubmitted).Assembly);
        services.AddScoped<Application.Visibility>();
        services.AddScoped<Application.OfferAccess>();
        services.AddScoped<Application.OfferApprovals>();
        services.AddScoped<IOfferNoticeDirectory, Application.OfferNoticeDirectory>();
        services.AddScoped<IApplicationNoticeDirectory, Application.ApplicationNoticeDirectory>();
        services.AddScoped<Application.CandidateViews>();
        services.AddScoped<Application.CandidateDuplicates>();
        services.AddScoped<Application.CandidateSearchEngine>();
        services.TryAddSingleton(new Application.SearchBudgets());
        services.AddScoped<Application.SavedViewStore>();
        services.AddScoped<Application.ApplicationStarter>();
        services.AddScoped<Application.ApplicationMover>();
        services.AddScoped<Application.BulkRunner>();
        services.AddScoped<Application.CandidateReserve>();
        services.AddScoped<IFileAccessPolicy, CandidateFileAccessPolicy>();
        services.AddScoped<ICandidateContactDirectory, CandidateContactDirectory>();
        services.AddScoped<IApplicationDirectory, ApplicationDirectory>();
        services.AddScoped<IPsychCheckDirectory, PsychCheckDirectory>();
        services.AddScoped<IRecruitingOverview, RecruitingOverview>();
        // Вакансії для знімків HR-метрик (Reports): без окладу.
        services.AddScoped<IVacancyFacts, VacancyFacts>();
        services.AddScoped<IPendingActionSource, RecruitingActionSource>();
        services.AddScoped<IOfferLetterDirectory, Application.OfferLetterDirectory>();
        services.AddScoped<IAcceptedOfferDirectory, Application.AcceptedOfferDirectory>();
        services.AddScoped<Application.InterviewPlanner>();
        // Календар (ADR-0036): один адаптер з конфігурації; InterviewCalendarStartupCheck не дає хосту стартувати із забороненим чи нереалізованим.
        if (Application.InterviewCalendarAdapters.Configured(configuration) == Application.InterviewCalendarAdapters.Stub)
            services.AddSingleton<Application.ICalendarProvider, Application.StubCalendarProvider>();
        else services.AddSingleton<Application.ICalendarProvider, Application.ManualCalendarProvider>();
        services.AddScoped<Application.InterviewCalendar>();
        services.AddScoped<IFeatureGuard, Application.InterviewCalendarGuard>();
        services.AddHostedService<Application.InterviewCalendarStartupCheck>();
        // Записи співбесід (ADR-0037) і сайти вакансій (ADR-0038): адаптери з конфігурації, заборонений чи нереалізований не дає хосту стартувати.
        services.AddSingleton(new FileUploadRules(Application.RecordingFileOwner.Module, Application.RecordingFileOwner.Extensions, RequireScan: false)
            { OwnMaxBytes = Application.RecordingFileOwner.MaxBytes });
        if (Application.MeetingRecordingAdapters.Configured(configuration) == Application.MeetingRecordingAdapters.Stub)
            services.AddSingleton<Application.IMeetingRecordings, Application.StubMeetingRecordings>();
        else services.AddSingleton<Application.IMeetingRecordings, Application.ManualMeetingRecordings>();
        services.AddScoped<Application.RecordingAccess>();
        services.AddScoped<Application.RecordingViews>();
        services.AddScoped<Application.RecordingStore>();
        services.AddScoped<IFileAccessPolicy, Application.RecordingFileAccessPolicy>();
        services.AddScoped<IRecordingJobs, Application.RecordingJobs>();
        foreach (var site in Application.JobBoardSites.All.Where(s => Application.JobBoardSites.IsStub(configuration, s.Code)))
            services.AddSingleton<Application.IJobBoard>(new Application.StubJobBoard(site.Code));
        services.AddScoped<Application.AdvertText>();
        services.AddScoped<Application.JobBoardPublisher>();
        services.AddScoped<IFeatureGuard, Application.JobBoardGuard>();
        services.AddScoped<IJobBoardJobs, Application.JobBoardJobs>();
        services.AddHostedService<Application.RecruitingAdaptersStartupCheck>();
        services.AddScoped<IInterviewNoticeDirectory, Application.InterviewNoticeDirectory>();
        services.AddScoped<IRecruitingJobs, Application.RecruitingJobs>();
        services.AddScoped<AiTasks.Contracts.IAiTaskType, Application.Ai.ResumeParseTaskType>();
        services.AddScoped<AiTasks.Contracts.IAiTaskType, Application.Ai.ShortlistTaskType>();
        services.AddScoped<AiTasks.Contracts.IAiTaskType, Application.Ai.InterviewQuestionsTaskType>();
        services.AddScoped<AiTasks.Contracts.IAiTaskType, Application.Ai.InterviewReviewTaskType>();
        services.AddHandlersFrom(typeof(RecruitingModule).Assembly);
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints) => RecruitingEndpoints.Map(endpoints);
}
