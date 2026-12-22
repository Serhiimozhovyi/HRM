using System.Text;
using Hrm.Modules.Engagement.Application;
using Hrm.Modules.Engagement.Contracts;
using Hrm.Platform.Calendar;
using Hrm.Platform.Security;

namespace Hrm.Modules.Engagement.Endpoints;

internal static class EngagementEndpoints
{
    /// <summary>Дозвіл будь-якого користувача HRM: власну анкету бачить кожен, область перевіряє обробник.</summary>
    private const string Me = "access.me.read";

    public static void Map(IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/engagement").WithTags("Engagement");
        g.AddEndpointFilter(async (ctx, next) =>
        {
            ctx.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(ctx);
        });

        var enps = g.MapGroup("/enps").RequireFeature(EngagementFeatureKeys.Enps);
        enps.MapGet("/", (Guid? departmentId, EnpsResults r, CancellationToken ct) => r.Overview(departmentId, ct))
            .WithName("getEnpsOverview").WithDescription("eNPS підрозділу в динаміці й розріз останнього опитування. Малі групи приховано. Чужий підрозділ — 404.")
            .RequirePermission(EngagementPermissionCodes.ResultRead);
        enps.MapGet("/my", (EnpsAnswers a, CancellationToken ct) => a.Mine(ct))
            .WithName("getMyEnps").RequirePermission(Me);
        enps.MapPost("/my", async (AnswerEnpsRequest body, EnpsAnswers a, CancellationToken ct) =>
            {
                await a.Answer(body, ct);
                return TypedResults.NoContent();
            })
            .WithName("answerEnps").WithDescription("Анонімна відповідь. Змінити її не можна: система не знає, яка з відповідей ваша.")
            .RequirePermission(Me);

        var surveys = enps.MapGroup("/surveys");
        surveys.MapGet("/", (EnpsSurveys s, CancellationToken ct) => s.List(ct)).WithName("listEnpsSurveys").RequirePermission(EngagementPermissionCodes.SurveyManage);
        surveys.MapPost("/", (SaveEnpsSurveyRequest body, EnpsSurveys s, CancellationToken ct) => s.Create(body, ct))
            .WithName("createEnpsSurvey").RequirePermission(EngagementPermissionCodes.SurveyManage);
        surveys.MapPut("/{id:guid}", (Guid id, SaveEnpsSurveyRequest body, EnpsSurveys s, CancellationToken ct) => s.Update(id, body, ct))
            .WithName("updateEnpsSurvey").RequirePermission(EngagementPermissionCodes.SurveyManage);
        surveys.MapDelete("/{id:guid}", async (Guid id, EnpsSurveys s, CancellationToken ct) => { await s.Delete(id, ct); return TypedResults.NoContent(); })
            .WithName("deleteEnpsSurvey").RequirePermission(EngagementPermissionCodes.SurveyManage);
        surveys.MapPost("/{id:guid}/launch", (Guid id, EnpsSurveys s, CancellationToken ct) => s.Launch(id, ct))
            .WithName("launchEnpsSurvey").RequirePermission(EngagementPermissionCodes.SurveyManage);
        surveys.MapPost("/{id:guid}/close", (Guid id, EnpsSurveys s, CancellationToken ct) => s.CloseByHand(id, ct))
            .WithName("closeEnpsSurvey").RequirePermission(EngagementPermissionCodes.SurveyManage);
        surveys.MapGet("/{id:guid}/comments", (Guid id, EnpsSurveys s, CancellationToken ct) => s.Comments(id, ct))
            .WithName("listEnpsComments").WithDescription("Коментарі завершеного опитування без підрозділу й автора. Порожньо, якщо їх менше за поріг.")
            .RequirePermission(EngagementPermissionCodes.SurveyManage);
        surveys.MapGet("/departments", (EngagementAccess a, CancellationToken ct) => a.Departments(EngagementPermissionCodes.SurveyManage, ct))
            .WithName("listEnpsDepartments").RequirePermission(EngagementPermissionCodes.SurveyManage);

        var plan = g.MapGroup("/plan").RequireFeature(EngagementFeatureKeys.Enps);
        plan.MapGet("/", (Guid? departmentId, PlanActions p, CancellationToken ct) => p.List(departmentId, ct))
            .WithName("getEngagementPlan").RequirePermission(EngagementPermissionCodes.ResultRead);
        plan.MapPost("/", (SavePlanActionRequest body, PlanActions p, CancellationToken ct) => p.Save(null, body, ct))
            .WithName("createPlanAction").RequirePermission(EngagementPermissionCodes.PlanManage);
        plan.MapPut("/{id:guid}", (Guid id, SavePlanActionRequest body, PlanActions p, CancellationToken ct) => p.Save(id, body, ct))
            .WithName("updatePlanAction").RequirePermission(EngagementPermissionCodes.PlanManage);
        plan.MapDelete("/{id:guid}", async (Guid id, PlanActions p, CancellationToken ct) => { await p.Delete(id, ct); return TypedResults.NoContent(); })
            .WithName("deletePlanAction").RequirePermission(EngagementPermissionCodes.PlanManage);
        plan.MapGet("/departments", (EngagementAccess a, CancellationToken ct) => a.Departments(EngagementPermissionCodes.PlanManage, ct))
            .WithName("listPlanDepartments").RequirePermission(EngagementPermissionCodes.PlanManage);

        var kpi = g.MapGroup("/kpis").RequireFeature(EngagementFeatureKeys.Kpi);
        kpi.MapGet("/", (int year, Guid? departmentId, KpiGoals k, CancellationToken ct) => k.List(year, departmentId, ct))
            .WithName("listKpis").RequirePermission(EngagementPermissionCodes.KpiManage);
        kpi.MapPost("/", (CreateKpiRequest body, KpiGoals k, CancellationToken ct) => k.Create(body, ct))
            .WithName("createKpi").RequirePermission(EngagementPermissionCodes.KpiManage);
        kpi.MapPut("/{id:guid}", (Guid id, UpdateKpiRequest body, KpiGoals k, CancellationToken ct) => k.Update(id, body, ct))
            .WithName("updateKpi").RequirePermission(EngagementPermissionCodes.KpiManage);
        kpi.MapPut("/{id:guid}/actual", (Guid id, SetKpiActualRequest body, KpiGoals k, CancellationToken ct) => k.SetActual(id, body, ct))
            .WithName("setKpiActual").RequirePermission(EngagementPermissionCodes.KpiManage);
        kpi.MapDelete("/{id:guid}", async (Guid id, KpiGoals k, CancellationToken ct) => { await k.Delete(id, ct); return TypedResults.NoContent(); })
            .WithName("deleteKpi").RequirePermission(EngagementPermissionCodes.KpiManage);
        kpi.MapGet("/departments", (EngagementAccess a, CancellationToken ct) => a.Departments(EngagementPermissionCodes.KpiManage, ct))
            .WithName("listKpiDepartments").RequirePermission(EngagementPermissionCodes.KpiManage);
        kpi.MapGet("/positions", (Guid departmentId, KpiGoals k, CancellationToken ct) => k.Positions(departmentId, ct))
            .WithName("listKpiPositions").RequirePermission(EngagementPermissionCodes.KpiManage);

        var agenda = g.MapGroup("/agenda").RequireFeature(EngagementFeatureKeys.Agenda).RequirePermission(EngagementPermissionCodes.AgendaOwn);
        agenda.MapGet("/", (DateTimeOffset from, DateTimeOffset to, Agenda a, CancellationToken ct) => a.List(from, to, ct)).WithName("listAgenda");
        agenda.MapPost("/", (SaveAgendaItemRequest body, Agenda a, CancellationToken ct) => a.Save(null, body, ct)).WithName("createAgendaItem");
        agenda.MapPut("/{id:guid}", (Guid id, SaveAgendaItemRequest body, Agenda a, CancellationToken ct) => a.Save(id, body, ct)).WithName("updateAgendaItem");
        agenda.MapPost("/{id:guid}/done", (Guid id, SetAgendaDoneRequest body, Agenda a, CancellationToken ct) => a.SetDone(id, body.Done, ct)).WithName("setAgendaItemDone");
        agenda.MapDelete("/{id:guid}", async (Guid id, Agenda a, CancellationToken ct) => { await a.Delete(id, ct); return TypedResults.NoContent(); }).WithName("deleteAgendaItem");
        agenda.MapGet("/{id:guid}/calendar", async (Guid id, Agenda a, CancellationToken ct) =>
                TypedResults.File(Encoding.UTF8.GetBytes(await a.File(id, ct)), CalendarFile.ContentType, "podiia.ics"))
            .WithName("getAgendaCalendarFile");
    }
}
