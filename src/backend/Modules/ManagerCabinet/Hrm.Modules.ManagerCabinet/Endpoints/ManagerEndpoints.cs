using Hrm.Modules.ManagerCabinet.Application;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;

namespace Hrm.Modules.ManagerCabinet.Endpoints;

internal static class ManagerEndpoints
{
    public static void Map(IEndpointRouteBuilder api)
    {
        // Відповіді містять ПІБ працівників і новачків: у кеші браузера чи проксі їх бути не повинно.
        var g = api.MapGroup("/manager").WithTags("ManagerCabinet");
        g.AddEndpointFilter(async (ctx, next) =>
        {
            ctx.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(ctx);
        });
        var feature = ManagerCabinetModule.Main.Key;

        g.MapGet("/scope", (IDispatcher d, CancellationToken ct) => d.Query(new GetScopeQuery(), ct))
            .WithName("getManagerScope").RequireFeature(feature).RequirePermission(ManagerCabinetPermissions.CabinetRead);

        g.MapGet("/summary", (Guid? departmentId, IDispatcher d, CancellationToken ct) => d.Query(new GetSummaryQuery(departmentId), ct))
            .WithName("getManagerSummary").RequireFeature(feature).RequirePermission(ManagerCabinetPermissions.CabinetRead);

        g.MapGet("/staffing", (Guid? departmentId, IDispatcher d, CancellationToken ct) => d.Query(new GetStaffingQuery(departmentId), ct))
            .WithName("getManagerStaffing").RequireFeature(feature).RequirePermission(ManagerCabinetPermissions.CabinetRead);

        g.MapGet("/team", (Guid? departmentId, string? q, string? cursor, IDispatcher d, CancellationToken ct) =>
                d.Query(new GetTeamQuery(departmentId, q, cursor), ct))
            .WithName("getManagerTeam").RequireFeature(feature).RequirePermission(ManagerCabinetPermissions.TeamRead);

        // Картка працівника: та сама область, що й у «Команді»; особа поза нею — 404. Перегляд пишеться в журнал доступу.
        g.MapGet("/team/{personId:guid}", (Guid personId, IDispatcher d, CancellationToken ct) => d.Query(new GetPersonQuery(personId), ct))
            .WithName("getManagerPerson").RequireFeature(feature).RequirePermission(ManagerCabinetPermissions.TeamRead);

        // Кабінет + дозвіл джерела: дві перевірки, область — перетин (кабінет доступу не розширює).
        g.MapGet("/vacancies", (Guid? departmentId, bool? mine, IDispatcher d, CancellationToken ct) =>
                d.Query(new GetVacanciesQuery(departmentId, mine == true), ct))
            .WithName("getManagerVacancies").RequireFeature(feature)
            .RequirePermission(ManagerCabinetPermissions.CabinetRead).RequirePermission(CabinetSections.VacancyPermission);

        g.MapGet("/newcomers", (Guid? departmentId, IDispatcher d, CancellationToken ct) => d.Query(new GetNewcomersQuery(departmentId), ct))
            .WithName("getManagerNewcomers").RequireFeature(feature)
            .RequirePermission(ManagerCabinetPermissions.CabinetRead).RequirePermission(CabinetSections.CasePermission);

        // HR-ризики (БВ-7): числа підрозділів без імен; джерела з власним дозволом обробник перевіряє сам і каже, чого бракує.
        g.MapGet("/risks", (Guid? departmentId, IDispatcher d, CancellationToken ct) => d.Query(new GetRisksQuery(departmentId), ct))
            .WithName("getManagerRisks").RequireFeature(feature).RequireFeature(ManagerCabinetModule.RisksFeature.Key)
            .RequirePermission(ManagerCabinetPermissions.CabinetRead);

        // Розвиток підрозділу (БВ-8): блоки без права-джерела приходять порожніми.
        g.MapGet("/people", (Guid? departmentId, IDispatcher d, CancellationToken ct) => d.Query(new GetPeopleQuery(departmentId), ct))
            .WithName("getManagerPeople").RequireFeature(feature).RequireFeature(ManagerCabinetModule.PeopleFeature.Key)
            .RequirePermission(ManagerCabinetPermissions.CabinetRead);

        // Відсутності (зріз 2): окремий дозвіл (вид «лікарняний» стосується здоров'я) і окремий тогл секцій.
        var absences = ManagerCabinetModule.AbsencesFeature.Key;
        g.MapGet("/absences", (Guid? departmentId, DateOnly? from, DateOnly? to, IDispatcher d, CancellationToken ct) =>
                d.Query(new GetAbsencesQuery(departmentId, from, to), ct))
            .WithName("getManagerAbsences").RequireFeature(feature).RequireFeature(absences)
            .RequirePermission(ManagerCabinetPermissions.CabinetRead).RequirePermission(ManagerCabinetPermissions.AbsenceRead);

        g.MapGet("/deadlines", (Guid? departmentId, int? days, IDispatcher d, CancellationToken ct) =>
                d.Query(new GetDeadlinesQuery(departmentId, days), ct))
            .WithName("getManagerDeadlines").RequireFeature(feature).RequireFeature(absences)
            .RequirePermission(ManagerCabinetPermissions.CabinetRead).RequirePermission(ManagerCabinetPermissions.TeamRead);

        // Вхідні потрібні не лише керівнику: лише автентифікація, а кожне джерело саме перевіряє дозволи й область.
        g.MapGet("/inbox", (string? module, IDispatcher d, CancellationToken ct) => d.Query(new GetInboxQuery(module), ct))
            .WithName("getManagerInbox").RequireFeature(feature).RequireAuthenticatedUser();
    }
}
