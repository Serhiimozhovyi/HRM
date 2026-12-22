using Hrm.Modules.ManagerCabinet.Application;
using Hrm.Modules.ManagerCabinet.Endpoints;
using Hrm.Platform.Messaging;
using Hrm.Platform.Modules;

namespace Hrm.Modules.ManagerCabinet;

public static class ManagerCabinetPermissions
{
    public const string CabinetRead = "manager.cabinet.read";
    public const string TeamRead = "manager.team.read";
    public const string AbsenceRead = "manager.absence.read";
}

/// <summary>
/// Кабінет керівника (TDD «зріз 1»): модуль без власних таблиць, схеми й DbContext. Лише збирає дані модулів-власників через їхні
/// Contracts (<c>IOrgOverview</c>, <c>IRecruitingOverview</c>, <c>IOnboardingOverview</c>) і вхідні дії через платформний порт
/// <c>IPendingActionSource</c>. Посилається на Org, Recruiting, Onboarding, Development, Reports, Access, Audit (Contracts; Audit — журнал доступу до календаря відсутностей); на нього не посилається ніхто.
/// </summary>
public sealed class ManagerCabinetModule : ModuleBase
{
    public const string CabinetRead = ManagerCabinetPermissions.CabinetRead;
    public const string TeamRead = ManagerCabinetPermissions.TeamRead;
    public const string AbsenceRead = ManagerCabinetPermissions.AbsenceRead;

    public static readonly FeatureDefinition Main = new(
        "manager-cabinet", "—", "Кабінет керівника",
        "Вмикає кабінет керівника: головну з плитками, команду, вакансії, новачків і вхідні дії (/api/v1/manager). Вимкнено — ендпоінти повертають 404, сторінок і пункту меню немає.");

    public static readonly FeatureDefinition TurnoverFeature = new(
        "manager-cabinet.turnover", "—", "Кабінет керівника: плинність",
        "Показує плинність за 12 місяців і ранню плинність на головній кабінету. Вимкнено до відповіді на Q-53 (чи містить вивантаження звільнених за 12–18 місяців): без цього цифра буде нулем або неправдою.");

    public static readonly FeatureDefinition AbsencesFeature = new(
        "manager-cabinet.absences", "—", "Кабінет керівника: відсутності команди",
        "Вмикає секції зрізу 2: «Стан працівників» на головній, календар відсутностей і графік відпусток (/manager/absences), «Найближчі строки» і позначку «відсутній до» в «Команді». Дані — з копії 1С в Org (файл кадровика чи заглушка Local/CI). Вимкнено — секції зникають, ендпоінти повертають 404.");

    public static readonly FeatureDefinition RisksFeature = new(
        "manager-cabinet.risks", "—", "Кабінет керівника: HR-ризики",
        "Показує підрозділи з ризиком масової плинності, постійного недоукомплектування й вигорання та числа за кожним висновком. Плинність і укомплектованість беруться зі звітів, відпустки й лікарняні — з відсутностей 1С. Людей поіменно немає, малі групи приховано. Вимкнено — вкладки немає.");

    public static readonly FeatureDefinition PeopleFeature = new(
        "manager-cabinet.people", "—", "Кабінет керівника: розвиток підрозділу",
        "Показує адаптацію новачків, готовність наступників на ключові посади й навчання підрозділу. Наступники видно лише за правами кадрового резерву й без імен. Частка тих, хто пішов у перші місяці, потребує функції «Кабінет керівника: плинність». Вимкнено — вкладки немає.");

    public override string Name => "ManagerCabinet";

    // Власних таблиць немає, але схема «mgr» зарезервована за модулем: Migrator створює порожню схему, а гранти hrm_app пропускають
    // схему, якої немає (AppRoleGrants ітерує pg_namespace).
    public override string Schema => "mgr";

    public override IReadOnlyList<FeatureDefinition> Features => [Main, TurnoverFeature, AbsencesFeature, RisksFeature, PeopleFeature];

    public override IReadOnlyList<SettingDefinition> Settings =>
    [
        .. RiskSettings.Definitions,
        new(ManagerCabinetSettings.EarlyLeaveDaysShort, "Кабінет керівника: звільнення в перші місяці, коротший строк, днів від прийому", SettingValueType.Int, "90", 1, 365,
            Permission: SettingDefinition.HrPolicyPermission),
        new(ManagerCabinetSettings.EarlyLeaveDays, "Кабінет керівника: звільнення в перші місяці, довший строк, днів від прийому", SettingValueType.Int, "183", 1, 365,
            Permission: SettingDefinition.HrPolicyPermission)
    ];

    public override IReadOnlyList<Permission> Permissions =>
    [
        new(CabinetRead, "Кабінет керівника: числа за підрозділами своєї області (укомплектованість, вакансії, новачки, стаж)"),
        new(TeamRead, "Кабінет керівника: поіменний склад підрозділів області (ПІБ, посада, дата прийому, стаж)"),
        new(AbsenceRead, "Кабінет керівника: відсутності працівників області (вид і дати, графік відпусток, залишки відпусток); вид «лікарняний» стосується здоров'я")
    ];

    public override void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<CabinetAreaResolver>();
        services.AddScoped<CabinetSections>();
        services.AddHandlersFrom(typeof(ManagerCabinetModule).Assembly);
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints) => ManagerEndpoints.Map(endpoints);
}
