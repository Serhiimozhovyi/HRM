using System.Text.Json;
using Hrm.Modules.Onboarding.Application;
using Hrm.Platform.Features;
using Hrm.Platform.Idempotency;
using Microsoft.AspNetCore.Mvc;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;

namespace Hrm.Modules.Onboarding.Endpoints;

/// <summary><c>leaverUserId</c> — обліковий запис працівника, якщо його не знайдено за особою Org (Q-33).</summary>
public sealed record CreateExitCaseRequest(Guid EmploymentId, DateOnly LastDay, DateOnly? NoticeDate, string? ReasonCategory, Guid? ManagerUserId, Guid? LeaverUserId);
/// <summary><c>leaverUserId</c>: null — не змінювати.</summary>
public sealed record UpdateExitCaseRequest(uint Version, DateOnly LastDay, DateOnly? NoticeDate, Guid? ManagerUserId, Guid? LeaverUserId);
public sealed record SetExitReasonRequest(string Category, string? Code, string? LegalBasis, string? Comment);
public sealed record ConfirmExitRequest(string Rehire, string? Comment);
public sealed record ExitAckRequest(Guid? FileId);
/// <summary><c>settledOn</c> — дата виплати, <c>reference</c> — номер відомості (без сум); обидва необов'язкові.</summary>
public sealed record ExitSettlementAckRequest(Guid? FileId, DateOnly? SettledOn = null, string? Reference = null);
public sealed record ExitArchiveAckRequest(string? Reference);
public sealed record CancelExitRequest(string Reason);
/// <summary><c>taskIds</c>: null чи порожній — усі відкриті пункти справи; інакше лише вибрані (до 100).</summary>
public sealed record RemindExitAssigneesRequest(IReadOnlyList<Guid>? TaskIds);
public sealed record AddExitTaskRequest(
    string Phase, string Category, string Title, string? Description, string AssigneeKind, string? AssigneeRole, int? OffsetDays, DateOnly? DueDate,
    bool? RequiresApproval);
public sealed record SubmitExitInterviewRequest(string FormCode, string? Mode, bool? Declined, JsonElement Answers, string? Comment);
public sealed record SubmitMyExitInterviewRequest(bool? Declined, JsonElement Answers, string? Comment);

/// <summary>Звільнення — другий вид справи модуля: <c>/api/v1/offboarding</c>. Усе за тоглами <c>onboarding</c> і <c>offboarding</c>.</summary>
internal static class OffboardingEndpoints
{
    public static void Map(IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/offboarding").WithTags("Offboarding");
        var module = OnboardingModule.ModuleFeature.Key;
        var feature = OnboardingModule.OffboardingFeature.Key;

        g.MapGet("/cases", (string? status, Guid? departmentId, DateOnly? from, DateOnly? to, bool? overdue, string? cursor, int? limit, Guid? requestId, string? q, IDispatcher d, CancellationToken ct) =>
                d.Query(new ListExitCasesQuery(status, departmentId, from, to, overdue, cursor, limit ?? 25, requestId, q), ct))
            .WithName("listExitCases").RequireFeature(module).RequireFeature(feature).RequirePermission(OffboardingPermissions.CaseRead);

        g.MapPost("/cases", async (CreateExitCaseRequest body, IDispatcher d, CancellationToken ct) =>
            {
                var result = await d.Send(new CreateExitCaseCommand(body.EmploymentId, body.LastDay, body.NoticeDate, body.ReasonCategory, body.ManagerUserId, body.LeaverUserId), ct);
                return TypedResults.Created($"/api/v1/offboarding/cases/{result.Id}", result);
            })
            .WithName("createExitCase").RequireFeature(module).RequireFeature(feature).RequirePermission(OffboardingPermissions.CaseManage);

        g.MapPost("/cases/from-onboarding/{onboardingCaseId:guid}", async (Guid onboardingCaseId, IDispatcher d, CancellationToken ct) =>
            {
                var result = await d.Send(new CreateExitFromOnboardingCommand(onboardingCaseId), ct);
                return TypedResults.Created($"/api/v1/offboarding/cases/{result.Id}", result);
            })
            .WithName("createExitCaseFromOnboarding").RequireFeature(module).RequireFeature(feature).RequirePermission(OffboardingPermissions.CaseManage)
            .RequirePermission(OnboardingPermissions.CaseManage);

        g.MapGet("/cases/{id:guid}", (Guid id, IDispatcher d, CancellationToken ct) => d.Query(new GetExitCaseQuery(id), ct))
            .WithName("getExitCase").RequireFeature(module).RequireFeature(feature).RequirePermission(OffboardingPermissions.CaseRead);

        g.MapPut("/cases/{id:guid}", (Guid id, UpdateExitCaseRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new UpdateExitCaseCommand(id, body.Version, body.LastDay, body.NoticeDate, body.ManagerUserId, body.LeaverUserId), ct))
            .WithName("updateExitCase").RequireFeature(module).RequireFeature(feature).RequirePermission(OffboardingPermissions.CaseManage);

        g.MapPut("/cases/{id:guid}/reason", (Guid id, SetExitReasonRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new SetExitReasonCommand(id, body.Category ?? "", body.Code, body.LegalBasis, body.Comment), ct))
            .WithName("setExitReason").RequireFeature(module).RequireFeature(feature).RequirePermission(OffboardingPermissions.CaseManage);

        // Підтвердження керівника: дозвіл читання справи, а те, що це керівник справи (чи кадровик без керівника), перевіряє обробник.
        g.MapPost("/cases/{id:guid}/manager-confirm", (Guid id, ConfirmExitRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new ConfirmExitCommand(id, body.Rehire ?? "", body.Comment), ct))
            .WithName("confirmExitByManager").RequireFeature(module).RequireFeature(feature).RequirePermission(OffboardingPermissions.CaseRead);

        g.MapPost("/cases/{id:guid}/order-ack", (Guid id, ExitAckRequest? body, IDispatcher d, CancellationToken ct) =>
                d.Send(new AckExitOrderCommand(id, body?.FileId), ct))
            .WithName("ackExitOrder").RequireFeature(module).RequireFeature(feature).RequirePermission(OffboardingPermissions.CaseManage);

        g.MapPost("/cases/{id:guid}/settlement-ack", (Guid id, ExitSettlementAckRequest? body, IDispatcher d, CancellationToken ct) =>
                d.Send(new AckExitSettlementCommand(id, body?.FileId, body?.SettledOn, body?.Reference), ct))
            .WithName("ackExitSettlement").RequireFeature(module).RequireFeature(feature).RequirePermission(OffboardingPermissions.CaseManage);

        g.MapPost("/cases/{id:guid}/archive-ack", (Guid id, ExitArchiveAckRequest? body, IDispatcher d, CancellationToken ct) =>
                d.Send(new AckExitArchiveCommand(id, body?.Reference), ct))
            .WithName("ackExitArchive").RequireFeature(module).RequireFeature(feature).RequirePermission(OffboardingPermissions.CaseManage)
            .WithSummary("Документи справи передано в особову справу.")
            .WithDescription("Статус separated або closed, інакше 409 exit_not_separated; бракує документів — 409 exit_documents_missing; повтор — 409 exit_archive_acked.");

        g.MapPost("/cases/{id:guid}/close", (Guid id, IDispatcher d, CancellationToken ct) => d.Send(new CloseExitCaseCommand(id), ct))
            .WithName("closeExitCase").RequireFeature(module).RequireFeature(feature).RequirePermission(OffboardingPermissions.CaseManage);

        g.MapPost("/cases/{id:guid}/cancel", (Guid id, CancelExitRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new CancelExitCaseCommand(id, body.Reason ?? ""), ct))
            .WithName("cancelExitCase").RequireFeature(module).RequireFeature(feature).RequirePermission(OffboardingPermissions.CaseManage);

        g.MapPost("/cases/{id:guid}/remind", (Guid id, RemindExitAssigneesRequest? body,
                [FromHeader(Name = IdempotencyEndpointExtensions.HeaderName)] string? idempotencyKey, IDispatcher d, CancellationToken ct) =>
                d.Send(new RemindExitAssigneesCommand(id, body?.TaskIds), ct))
            .WithName("remindExitAssignees")
            .WithSummary("Нагадати виконавцям відкритих пунктів обхідного листа (усім або вибраним taskIds).")
            .WithDescription(
                "Дозвіл offboarding.case.manage в області підрозділу справи; чужа чи неіснуюча справа — 404. Нагадування йде тим самим конвеєром сповіщень " +
                "(застосунок і email), у тексті немає причин, рекомендацій і відповідей. Працівник, що звільняється, отримує лише нагадування за власними " +
                "пунктами. Не частіше ніж раз на offboarding.remind-cooldown-hours (4 за замовчуванням) на справу: 429 remind_rate_limited із Retry-After і " +
                "nextAllowedAt. 409 remind_nothing_to_send — немає відкритих пунктів із виконавцем (ліміт не витрачається); 409 case_closed; 422 remind_task_unknown — " +
                "серед taskIds є пункт не цієї справи. Заголовок Idempotency-Key необов'язковий: повтор повертає ту саму відповідь. У відповіді — кількості по " +
                "виконавцях. Подія додається в історію справи (assignees_reminded).")
            .Produces<ExitReminderResultDto>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .RequireFeature(module).RequireFeature(feature).RequirePermission(OffboardingPermissions.CaseManage)
            .WithIdempotency(required: false);

        g.MapGet("/cases/{id:guid}/history", (Guid id, IDispatcher d, CancellationToken ct) => d.Query(new GetExitHistoryQuery(id), ct))
            .WithName("getExitHistory").RequireFeature(module).RequireFeature(feature).RequirePermission(OffboardingPermissions.CaseRead);

        g.MapPost("/cases/{id:guid}/tasks", async (Guid id, AddExitTaskRequest body, IDispatcher d, CancellationToken ct) =>
            {
                var result = await d.Send(new AddExitTaskCommand(id, body.Phase ?? "", body.Category ?? "", body.Title ?? "", body.Description,
                    body.AssigneeKind ?? "", body.AssigneeRole, body.OffsetDays, body.DueDate, body.RequiresApproval ?? false), ct);
                return TypedResults.Created($"/api/v1/offboarding/cases/{id}", result);
            })
            .WithName("addExitTask").RequireFeature(module).RequireFeature(feature).RequirePermission(OffboardingPermissions.CaseRead);

        // Індивідуальні відповіді: дозвіл читання справи на вході, а право читати відповіді (HRBP підрозділу) перевіряє обробник (інакше 404).
        g.MapGet("/cases/{id:guid}/interview", (Guid id, IDispatcher d, CancellationToken ct) => d.Query(new GetExitInterviewsQuery(id), ct))
            .WithName("getExitInterviews").RequireFeature(module).RequireFeature(feature).RequirePermission(OffboardingPermissions.CaseRead);

        g.MapPost("/cases/{id:guid}/interview", (Guid id, SubmitExitInterviewRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new SubmitExitInterviewCommand(id, body.FormCode ?? "", body.Mode, body.Declined ?? false, body.Answers, body.Comment), ct))
            .WithName("submitExitInterview").RequireFeature(module).RequireFeature(feature).RequirePermission(OffboardingPermissions.InterviewRespond);

        g.MapGet("/forms/{code}", (string code, IDispatcher d, CancellationToken ct) => d.Query(new GetExitFormQuery(code), ct))
            .WithName("getExitForm").RequireFeature(module).RequireFeature(feature).RequirePermission(OffboardingPermissions.InterviewRespond);

        g.MapGet("/my", (IDispatcher d, CancellationToken ct) => d.Query(new GetMyExitQuery(), ct))
            .WithName("getMyExit").RequireFeature(module).RequireFeature(feature).RequirePermission(OffboardingPermissions.MyExit);

        g.MapPost("/my/interview", (SubmitMyExitInterviewRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new SubmitMyExitInterviewCommand(body.Declined ?? false, body.Answers, body.Comment), ct))
            .WithName("submitMyExitInterview").RequireFeature(module).RequireFeature(feature).RequirePermission(OffboardingPermissions.MyExit);

        var intents = g.MapGroup("").RequireFeature(module).RequireFeature(feature).RequireFeature(OnboardingModule.LeaveIntentFeature.Key);
        intents.AddEndpointFilter(async (ctx, next) =>
        {
            ctx.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(ctx);
        });
        intents.MapGet("/my/intent", (LeaveIntents s, CancellationToken ct) => s.Mine(ct))
            .WithName("getMyLeaveIntent").WithDescription("Моє відкрите звернення й імена HR-партнерів, які його побачать.").RequirePermission("access.me.read");
        intents.MapPost("/my/intent", (SubmitLeaveIntentRequest body, LeaveIntents s, CancellationToken ct) => s.Submit(body, ct))
            .WithName("submitLeaveIntent").RequirePermission("access.me.read");
        intents.MapPost("/my/intent/withdraw", async (LeaveIntents s, CancellationToken ct) => { await s.Withdraw(ct); return TypedResults.NoContent(); })
            .WithName("withdrawLeaveIntent").WithDescription("Відкликати: текст стирається, HR-партнер звернення більше не бачить.").RequirePermission("access.me.read");
        intents.MapGet("/intents", (bool? closed, LeaveIntents s, CancellationToken ct) => s.List(closed ?? false, ct))
            .WithName("listLeaveIntents").RequirePermission(OffboardingPermissions.IntentRead);
        intents.MapGet("/intents/{id:guid}", (Guid id, LeaveIntents s, CancellationToken ct) => s.Get(id, ct))
            .WithName("getLeaveIntent").RequirePermission(OffboardingPermissions.IntentRead);
        intents.MapPost("/intents/{id:guid}/take", (Guid id, LeaveIntents s, CancellationToken ct) => s.Take(id, ct))
            .WithName("takeLeaveIntent").RequirePermission(OffboardingPermissions.IntentRead);
        intents.MapPost("/intents/{id:guid}/close", (Guid id, CloseLeaveIntentRequest body, LeaveIntents s, CancellationToken ct) => s.Close(id, body, ct))
            .WithName("closeLeaveIntent").RequirePermission(OffboardingPermissions.IntentRead);

        g.MapGet("/analytics", (string? period, DateOnly? from, Guid? departmentId, IDispatcher d, CancellationToken ct) =>
                d.Query(new GetExitAnalyticsQuery(period, from, departmentId), ct))
            .WithName("getExitAnalytics").RequireFeature(module).RequireFeature(feature).RequirePermission(OffboardingPermissions.AnalyticsRead);

        g.MapGet("/reference", (IDispatcher d, CancellationToken ct) => d.Query(new GetExitReferenceQuery(), ct))
            .WithName("getExitReference").RequireFeature(module).RequireFeature(feature).RequirePermission(OffboardingPermissions.CaseRead);

        g.MapGet("/people", (string? q, IDispatcher d, CancellationToken ct) => d.Query(new SearchExitPeopleQuery(q ?? ""), ct))
            .WithName("searchExitPeople").RequireFeature(module).RequireFeature(feature).RequirePermission(OffboardingPermissions.CaseManage);

        g.MapGet("/people/{personId:guid}/employments", (Guid personId, IDispatcher d, CancellationToken ct) => d.Query(new ListExitEmploymentsQuery(personId), ct))
            .WithName("listExitEmployments").RequireFeature(module).RequireFeature(feature).RequirePermission(OffboardingPermissions.CaseManage);
    }
}
