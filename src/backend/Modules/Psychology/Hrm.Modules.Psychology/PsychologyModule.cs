using Microsoft.Extensions.Logging;
using Hrm.Modules.Psychology.Application;
using Hrm.Modules.Psychology.Endpoints;
using Hrm.Modules.Psychology.Infrastructure;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Modules;
using Hrm.Platform.Persistence;
using Hrm.Platform.Security;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hrm.Modules.Psychology;

public static class PsychologyPermissions
{
    public const string Workspace = "psych.workspace";
    public const string StaffManage = "psych.staff.manage";
    public const string BookingSelf = "psych.booking.self";
    public const string StatsRead = "psych.stats.read";
}

/// <summary>
/// Психологічна підтримка: запис працівника на консультацію й картка консультації (ADR-0014, SDR-0001). Окрема схема <c>psych</c>,
/// окрема роль БД <c>hrm_psych</c>, окремі ключі шифрування, власні журнали й outbox. Жодна інша схема й жоден інший модуль не
/// бачать її даних; назовні — лише сигнали без змісту (<see cref="Hrm.Modules.Notifications.Contracts.IUserNotifications"/>).
/// </summary>
public sealed class PsychologyModule : ModuleBase
{
    public const string StatsRead = PsychologyPermissions.StatsRead;

    public static readonly IsolatedSchemaRole Isolation = new("hrm_psych", "psych", ["change_log", "access_log"]);

    public static readonly FeatureDefinition Main = new(
        "psych", "—", "Психологічна підтримка",
        "Вмикає кабінет психолога й запис працівників: розклад, картки консультацій. Вимкнено — ендпоінти /api/v1/psych відповідають 404. Вмикати лише після перевірки ролей БД (deploy/README.md).");

    public static readonly FeatureDefinition SelfBooking = new(
        "psych.self-booking", "—", "Самозапис працівників на консультацію",
        "Дозволяє працівнику бачити вільні слоти й записуватись, переносити та скасовувати запис. Вимкнено — записує лише психолог.");

    public static readonly FeatureDefinition Reminders = new(
        "psych.reminders", "—", "Нагадування про консультації",
        "Вмикає джобу psych-reminders: нагадування за день і за 2 години (лише дата, час і формат). Вимкнено — джоба нічого не робить.");

    public static readonly FeatureDefinition StaffReminder = new(
        "psych.staff-reminder", "—", "Нагадування психологу про консультації дня",
        "Щоранку психолог отримує повідомлення з кількістю консультацій на сьогодні й часом першої, без імен і тем (час — psych.reminder.staff-time). Працює разом із psych.reminders. Вимкнено — повідомлення немає.");

    public static readonly FeatureDefinition Stats = new(
        "psych.stats", "—", "Агрегована статистика для HR",
        "Показує HR і керівництву агрегати по підприємствах (без імен; групи менше за поріг приховано). Вимкнено — ендпоінт відповідає 404.");

    public static readonly FeatureDefinition Retention = new(
        "psych.retention", "—", "Ретенція даних психологічної підтримки",
        "Вмикає нічну джобу psych-retention: знищує картки старші за Settings psych.retention.years (3 роки) і журнали. Вимкнено — джоба лише попереджає в логах.");

    public static readonly FeatureDefinition NamesOnDemand = new(
        "psych.names-on-demand", "—", "Імена клієнтів лише за окремою дією",
        "Ім'я клієнта (і посада з підрозділом знімка Org) зникає зі списку консультацій, розкладу, картки й історії: інтерфейс показує код клієнта, а ім'я віддає окремий запит після запису в журнал доступу. Також список консультацій і розклад показують лише власні (головний бачить чужий розклад і картки). Вмикати разом із фронтендом v4. Вимкнено — поведінка як раніше.");

    public static readonly FeatureDefinition Assessments = new(
        "psych.assessments", "—", "Психодіагностика й співбесіди кандидатів",
        "Черга кандидатів на етапі «Перевірка психолога» і картки психодіагностики та співбесід з висновком (потребує psych). Вимкнено — ендпоінти /api/v1/psych/assessments відповідають 404, нових карток немає. Вмикати після відповідей на Q-195, Q-196 і Q-197.");

    public static readonly FeatureDefinition AdaptationNotes = new(
        "psych.assessments.adaptation-notes", "—", "Рекомендації для адаптації в карті найму",
        "Рекомендації психолога для адаптації кандидата виходять у карту найму рекрутеру й керівнику разом із висновком (Q-40). Вимкнено — карта найму показує лише висновок, картка психолога — adaptationNotesShared: false. Вмикати лише після відповіді на Q-40.");

    public static readonly FeatureDefinition Groups = new(
        "psych.groups", "—", "Групові заходи психологічної служби",
        "Розділ «Заходи» кабінету психолога: групові сеанси БСТ, тренінги, вебінари, лекції, групи підтримки — картки, анонс, скасування, учасники зі згодою (ADR-0026). Вимкнено — ендпоінти /api/v1/psych/groups відповідають 404.");

    public static readonly FeatureDefinition GroupFeedback = new(
        "psych.groups.feedback", "—", "Анонімне опитування після заходу",
        "Після проведення заходу учасникам «був» відкривається вікно оцінки 1–5 (psych.groups.feedback-days); відповіді без зв'язку з людиною, результати — лише після закриття вікна й від порогу psych.stats.min-group (ADR-0026). Вимкнено — ендпоінти опитування відповідають 404, джоба psych-group-feedback нічого не робить.");

    public static readonly FeatureDefinition GroupFeedbackComments = new(
        "psych.groups.feedback-comments", "—", "Коментарі в анонімному опитуванні",
        "Дозволяє необов'язковий коментар в опитуванні після заходу; ведучий і головний бачать коментарі перемішаними від psych.groups.feedback-comments-min відповідей (стиль тексту в малій групі видає автора). Вимкнено — коментар не приймається й не показується.");

    public static readonly FeatureDefinition GroupsSelfRegistration = new(
        "psych.groups.self-registration", "—", "Самозапис працівників на групові заходи",
        "Працівник бачить анонсовані заходи своєї аудиторії з вільними місцями, реєструється зі згодою й скасовує участь; заходи — у «Моїх записах» (ADR-0026). Вимкнено — ендпоінти /api/v1/psych/my/groups відповідають 404, учасників додає лише психолог.");

    public static readonly FeatureDefinition GroupsWaitlist = new(
        "psych.groups.waitlist", "—", "Лист очікування на групові заходи",
        "Коли місць немає, працівник записується в лист очікування; звільнене місце пропонується першому в черзі з обмеженим часом на підтвердження (psych.groups.offer-hours), прострочена пропозиція переходить до наступного (ADR-0026). Вимкнено — нових записів у чергу немає (повний захід відповідає 409 group_full), а наявна черга дообслуговується: пропозиції й далі видаються й спливають.");

    public static readonly FeatureDefinition Materials = new(
        "psych.materials", "—", "Бібліотека матеріалів психологічної підтримки",
        "Психологи публікують рекомендації, вправи й пам'ятки (текст, посилання, файл), працівники читають їх у розділі «Підтримка». Хто що читав, не фіксується. Файли зберігає спільне сховище файлів (ADR-0033). Вимкнено — ендпоінти й сторінки відповідають 404.");

    public static readonly FeatureDefinition Reports = new(
        "psych.reports", "—", "Звіти психологічної служби",
        "Шість звітів служби (консультації, психодіагностика, співбесіди, сеанси БСТ, тренінги й заходи, зведений): головному психологу — уся служба, психологу — власна діяльність, HR (разом з psych.stats) — агрегати підприємств. Без імен клієнтів і кандидатів, малі групи приховано, кожен перегляд — у журналі доступу. Вимкнено — ендпоінти звітів відповідають 404.");

    public override string Name => "Psychology";
    public override string Schema => "psych";
    public override Type DbContextType => typeof(PsychDbContext);
    public override IReadOnlyList<FeatureDefinition> Features => [Main, SelfBooking, Reminders, StaffReminder, Stats, Retention, NamesOnDemand, Assessments, AdaptationNotes, Groups, GroupsSelfRegistration, GroupsWaitlist, GroupFeedback, GroupFeedbackComments, Reports, Materials];

    public override IReadOnlyList<SettingDefinition> Settings =>
    [
        new(PsychSettings.StaffDayTimeKey, "Психологічна підтримка: о котрій нагадувати психологу про консультації дня (Київ)", SettingValueType.Time, PsychSettings.DefaultStaffDayTime)
    ];

    public override IReadOnlyList<Permission> Permissions =>
    [
        new(PsychologyPermissions.Workspace, "Кабінет психолога: розклад, картки консультацій", Isolated: true),
        new(PsychologyPermissions.StaffManage, "Керування складом психологів (головний психолог)", Isolated: true),
        new(PsychologyPermissions.BookingSelf, "Запис працівника на консультацію психолога"),
        new(PsychologyPermissions.StatsRead, "Агрегована статистика психологічної підтримки")
    ];

    public override void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddHrmDbContext<PsychDbContext>(configuration, Schema, "HrmPsych");
        services.TryAddSingleton<IOutboxEventRegistry<PsychDbContext>>(new LocalEventRegistry<PsychDbContext>(typeof(PsychologyModule).Assembly));
        services.AddScoped(sp => new OutboxDispatcher<PsychDbContext>(
            sp, sp.GetRequiredService<PsychDbContext>(), sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<IOutboxEventRegistry<PsychDbContext>>(), sp.GetRequiredService<ILogger<OutboxDispatcher<PsychDbContext>>>()));
        services.AddDomainFieldProtection(configuration, FieldProtectionRegistration.PsychKey, "Psychology:Encryption", "psych");
        services.AddSingleton(Isolation);
        services.AddSingleton(PsychRoleGrants.Script);

        services.AddSingleton<PsychAvailability>();
        services.AddScoped<PsychCrypto>();
        services.AddScoped<PsychGate>();
        services.AddScoped<PsychAccessLogger>();
        services.AddScoped<PsychSettings>();
        services.AddScoped<ClientService>();
        services.AddScoped<SelfBookingService>();
        services.AddScoped<SelfGroupService>();
        services.AddScoped<ScheduleService>();
        services.AddScoped<ConsultationService>();
        services.AddScoped<StaffService>();
        services.AddScoped<StatsService>();
        services.AddScoped<ReportsService>();
        services.AddScoped<AssessmentService>();
        services.AddScoped<GroupService>();
        services.AddScoped<GroupFeedbackService>();
        services.AddScoped<GroupWaitlist>();
        services.AddScoped<MaterialService>();
        // IFileAccessPolicy не реєструємо навмисно: спільний getFile для цих файлів відповідає 404 (він пише, хто завантажив).
        services.AddSingleton(new Hrm.Modules.Files.Contracts.FileUploadRules(MaterialFileOwner.Module, MaterialFileOwner.Extensions, RequireScan: true));
        // Порт висновку для карти найму (ADR-0024): єдиний вихід даних карток кандидатів зі схеми psych.
        services.AddScoped<Hrm.Modules.Recruiting.Contracts.IPsychAssessmentStatusSource, PsychConclusionSource>();
        services.AddScoped<PsychNotifier>();
        services.AddScoped<PsychReadService>();
        services.AddScoped<IPsychJobs, PsychJobs>();
        services.AddSingleton<PsychBootstrap>();
        services.AddScoped<IFeatureGuard, PsychFeatureGuard>();
        services.AddHandlersFrom(typeof(PsychologyModule).Assembly);
    }

    public override void AddWebServices(IServiceCollection services, IConfiguration configuration) =>
        services.AddHostedService<PsychBootstrapService>();

    public override void MapEndpoints(IEndpointRouteBuilder endpoints) => PsychEndpoints.Map(endpoints);
}

/// <summary>Тогли <c>psych*</c> не вмикаються, поки модуль недоступний (ключі, рядок HrmPsych, ізоляція ролей БД).</summary>
internal sealed class PsychFeatureGuard(PsychAvailability availability) : IFeatureGuard
{
    public async Task EnsureCanEnable(string key, CancellationToken ct = default)
    {
        if (!key.StartsWith("psych", StringComparison.Ordinal)) return;
        availability.Invalidate();
        if (await availability.Problem(ct) is { } problem)
            throw new Hrm.Platform.Domain.AppException(problem, "Психологічна підтримка недоступна: перевірте ключі шифрування, рядок HrmPsych і ролі БД.");
    }
}
