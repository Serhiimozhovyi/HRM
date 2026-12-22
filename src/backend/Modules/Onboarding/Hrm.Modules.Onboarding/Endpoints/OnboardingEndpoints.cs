using System.Text.Json;
using Hrm.Modules.Onboarding.Application;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Onboarding.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Mvc;

namespace Hrm.Modules.Onboarding.Endpoints;

public sealed record CreateCaseRequest(Guid StaffingUnitId, string FullName, string? PersonalEmail, Guid? ManagerUserId, DateOnly? StartDate);

public sealed record UpdateCaseRequest(
    uint Version, DateOnly? StartDate, TimeOnly? FirstDayTime, string? WorkAddress, string? MeetBy, DateOnly? ProbationEndDate,
    Guid? MentorUserId, Guid? ManagerUserId, bool? PaperMode, string? PersonalEmail);

public sealed record AssignMentorRequest(Guid? MentorUserId);

public sealed record ApplyTemplateRequest(Guid TemplateId);
public sealed record CancelCaseRequest(string Reason);
public sealed record ExcludeFromAutomationRequest(string Reason);
public sealed record LinkUserRequest(Guid UserId);

public sealed record AddTaskRequest(
    string Phase, string Category, string Title, string? Description, string AssigneeKind, string? AssigneeRole, int? OffsetDays,
    DateOnly? DueDate, bool? RequiresApproval);

public sealed record EditTaskRequest(string Title, string? Description, string AssigneeKind, string? AssigneeRole, DateOnly? DueDate);
public sealed record RejectTaskRequest(string Comment);
public sealed record CompleteTaskRequest(string? Comment, Guid? FileId, string? WorkEmail, bool? PaperOriginal = null);
public sealed record MeetingRequest(DateTimeOffset HeldAt, string? Comment);
public sealed record SubmitResponseRequest(string FormCode, JsonElement Answers, string? Comment, bool? OnPaper);
public sealed record ProbationDecisionRequest(string Decision, DateOnly? NewEndDate, int? Readiness, string? Comment);
public sealed record AckRequest(Guid? FileId);
public sealed record CreateTemplateProposalRequest(Guid DepartmentId, Guid? PositionId, string? Comment, IReadOnlyList<TemplateItemInput>? Items);
public sealed record DecideTemplateProposalRequest(string? Comment, string? CurrentStamp = null);

public sealed record SaveTemplateRequest(string Name, Guid? PositionId, Guid? DepartmentId, IReadOnlyList<TemplateItemInput>? Items, string? Process = null);

internal static class OnboardingEndpoints
{
    // 20 МБ — ліміт Settings files.max-bytes; +1 МБ на службові частини multipart.
    private const long MaxUpload = 21L * 1024 * 1024;

    /// <summary>Шаблони звільнення доступні лише за тоглом <c>offboarding</c> (інакше 404, як і решта процесу).</summary>
    private static async Task EnsureProcess(string? process, IFeatureToggles toggles, CancellationToken ct)
    {
        if (process == TemplateProcesses.Offboarding && !await toggles.IsEnabled(OnboardingFeatureKeys.Offboarding, ct))
            throw new NotFoundException("not_found", "Не знайдено.");
    }

    public static void Map(IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/onboarding").WithTags("Onboarding");
        var module = OnboardingModule.ModuleFeature.Key;
        var probation = OnboardingModule.ProbationFeature.Key;
        var cabinet = OnboardingModule.NewcomerCabinetFeature.Key;

        // ---- Справи ----
        g.MapGet("/cases", (string? status, Guid? departmentId, DateOnly? startFrom, DateOnly? startTo, bool? overdue, string? cursor, int? limit,
                Guid? applicationId, string? q, IDispatcher d, CancellationToken ct) =>
                d.Query(new ListCasesQuery(status, departmentId, startFrom, startTo, overdue, cursor, limit ?? 25, applicationId, q), ct))
            .WithName("listOnboardingCases").RequireFeature(module).RequirePermission(OnboardingPermissions.CaseRead);

        g.MapPost("/cases", async (CreateCaseRequest body, IDispatcher d, CancellationToken ct) =>
            {
                var result = await d.Send(new CreateCaseCommand(body.StaffingUnitId, body.FullName, body.PersonalEmail, body.ManagerUserId, body.StartDate), ct);
                return TypedResults.Created($"/api/v1/onboarding/cases/{result.Id}", result);
            })
            .WithName("createOnboardingCase").RequireFeature(module).RequirePermission(OnboardingPermissions.CaseManage);

        g.MapGet("/cases/{id:guid}", (Guid id, IDispatcher d, CancellationToken ct) => d.Query(new GetCaseQuery(id), ct))
            .WithName("getOnboardingCase").RequireFeature(module).RequirePermission(OnboardingPermissions.CaseRead);

        g.MapPut("/cases/{id:guid}", (Guid id, UpdateCaseRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new UpdateCaseCommand(id, body.Version, body.StartDate, body.FirstDayTime, body.WorkAddress, body.MeetBy,
                    body.ProbationEndDate, body.MentorUserId, body.ManagerUserId, body.PaperMode, body.PersonalEmail), ct))
            .WithName("updateOnboardingCase").RequireFeature(module).RequirePermission(OnboardingPermissions.CaseWrite);

        g.MapPost("/cases/{id:guid}/template", (Guid id, ApplyTemplateRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new ApplyTemplateCommand(id, body.TemplateId), ct))
            .WithName("applyOnboardingTemplate").RequireFeature(module).RequirePermission(OnboardingPermissions.CaseManage);

        // Наставник: кадровик або керівник своєї справи (задача «Призначити наставника»).
        g.MapPut("/cases/{id:guid}/mentor", (Guid id, AssignMentorRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new AssignMentorCommand(id, body.MentorUserId), ct))
            .WithName("assignOnboardingMentor").RequireFeature(module).RequirePermission(OnboardingPermissions.PlanEdit);

        g.MapPost("/cases/{id:guid}/cancel", (Guid id, CancelCaseRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new CancelCaseCommand(id, body.Reason ?? ""), ct))
            .WithName("cancelOnboardingCase").RequireFeature(module).RequirePermission(OnboardingPermissions.CaseManage);

        // Виключення новачка з автоматизації навчання й адаптації (БВ-7).
        var exclusion = OnboardingModule.AutomationExclusionFeature.Key;
        g.MapPost("/cases/{id:guid}/automation/exclude", (Guid id, ExcludeFromAutomationRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new ExcludeFromAutomationCommand(id, body.Reason ?? ""), ct))
            .WithName("excludeOnboardingFromAutomation")
            .WithDescription("Зупинити нагадування новачку й автопризначення навчання; пункти плану лишаються. 409 — already_excluded, case_closed.")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireFeature(module).RequireFeature(exclusion).RequirePermission(OnboardingPermissions.CaseManage);

        g.MapPost("/cases/{id:guid}/automation/resume", (Guid id, IDispatcher d, CancellationToken ct) => d.Send(new ResumeAutomationCommand(id), ct))
            .WithName("resumeOnboardingAutomation").WithDescription("Повернути автоматизацію. 409 — not_excluded, case_closed.")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireFeature(module).RequireFeature(exclusion).RequirePermission(OnboardingPermissions.CaseManage);

        g.MapPost("/cases/{id:guid}/link-user", (Guid id, LinkUserRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new LinkUserCommand(id, body.UserId), ct))
            .WithName("linkOnboardingUser").RequireFeature(module).RequirePermission(OnboardingPermissions.CaseManage);

        g.MapDelete("/cases/{id:guid}/link-user", (Guid id, IDispatcher d, CancellationToken ct) => d.Send(new LinkUserCommand(id, null), ct))
            .WithName("unlinkOnboardingUser").RequireFeature(module).RequirePermission(OnboardingPermissions.CaseManage);

        // Перегляд листа віддає Notifications (GET /cases/{id}/welcome-letter): Onboarding не посилається на Notifications.
        g.MapPost("/cases/{id:guid}/welcome-letter/send", (Guid id, IDispatcher d, CancellationToken ct) => d.Send(new SendWelcomeCommand(id), ct))
            .WithName("sendOnboardingWelcomeLetter").RequireFeature(module).RequirePermission(OnboardingPermissions.CaseWrite);

        g.MapGet("/cases/{id:guid}/history", (Guid id, IDispatcher d, CancellationToken ct) => d.Query(new GetHistoryQuery(id), ct))
            .WithName("getOnboardingHistory").RequireFeature(module).RequirePermission(OnboardingPermissions.CaseRead);

        g.MapGet("/people", (string? q, IDispatcher d, CancellationToken ct) => d.Query(new SearchPeopleQuery(q ?? ""), ct))
            .WithName("searchOnboardingPeople").RequireFeature(module).RequirePermission(OnboardingPermissions.PlanEdit);

        // ---- План: редагування, погодження, виконання ----
        g.MapPost("/cases/{id:guid}/tasks", async (Guid id, AddTaskRequest body, IDispatcher d, CancellationToken ct) =>
            {
                var result = await d.Send(new AddTaskCommand(id, body.Phase, body.Category, body.Title, body.Description, body.AssigneeKind,
                    body.AssigneeRole, body.OffsetDays, body.DueDate, body.RequiresApproval ?? false), ct);
                return TypedResults.Created($"/api/v1/onboarding/cases/{id}", result);
            })
            .WithName("addOnboardingTask").RequireFeature(module).RequirePermission(OnboardingPermissions.PlanEdit);

        g.MapPut("/tasks/{id:guid}", (Guid id, EditTaskRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new EditTaskCommand(id, body.Title, body.Description, body.AssigneeKind, body.AssigneeRole, body.DueDate), ct))
            .WithName("editOnboardingTask").RequireFeature(module).RequirePermission(OnboardingPermissions.PlanEdit);

        g.MapPost("/tasks/{id:guid}/skip", (Guid id, IDispatcher d, CancellationToken ct) => d.Send(new SkipTaskCommand(id), ct))
            .WithName("skipOnboardingTask").RequireFeature(module).RequirePermission(OnboardingPermissions.PlanEdit);

        g.MapPost("/tasks/{id:guid}/approve", (Guid id, IDispatcher d, CancellationToken ct) => d.Send(new ApproveTaskCommand(id), ct))
            .WithName("approveOnboardingTask").RequireFeature(module).RequirePermission(OnboardingPermissions.TaskApprove);

        g.MapPost("/tasks/{id:guid}/reject", (Guid id, RejectTaskRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new RejectTaskCommand(id, body.Comment ?? ""), ct))
            .WithName("rejectOnboardingTask").RequireFeature(module).RequirePermission(OnboardingPermissions.TaskApprove);

        g.MapPost("/tasks/{id:guid}/complete", (Guid id, CompleteTaskRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new CompleteTaskCommand(id, body.Comment, body.FileId, body.WorkEmail, body.PaperOriginal ?? false), ct))
            .WithName("completeOnboardingTask").RequireFeature(module).RequirePermission(OnboardingPermissions.TaskComplete);

        g.MapPost("/tasks/{id:guid}/files", async (Guid id, IFormFile? file, IDispatcher d, CancellationToken ct) =>
            {
                if (file is null || file.Length == 0) throw new AppException("file_missing", "Додайте файл у полі «file».", 400);
                await using var stream = file.OpenReadStream();
                return await d.Send(new UploadTaskFileCommand(id, stream, file.FileName, file.ContentType), ct);
            })
            .WithName("uploadOnboardingTaskFile")
            .WithMetadata(new RequestSizeLimitAttribute(MaxUpload), new RequestFormLimitsAttribute { MultipartBodyLengthLimit = MaxUpload })
            .DisableAntiforgery()
            .Accepts<IFormFile>("multipart/form-data")
            .RequireFeature(module).RequirePermission(OnboardingPermissions.TaskComplete);

        // Виконаний пункт-документ без файлу: паперовий оригінал у кадровій службі (виконавець або кадровик справи).
        g.MapPost("/tasks/{id:guid}/paper-original", (Guid id, IDispatcher d, CancellationToken ct) => d.Send(new MarkPaperOriginalCommand(id), ct))
            .WithName("markOnboardingPaperOriginal").RequireFeature(module).RequirePermission(OnboardingPermissions.TaskComplete);

        // ---- Контроль справ обох процесів (TDD «case-control») ----
        g.MapGet("/control", (string? process, string? issue, Guid? departmentId, string? cursor, int? limit, IDispatcher d, CancellationToken ct) =>
                d.Query(new ListCaseControlQuery(process, issue, departmentId, cursor, limit ?? 25), ct))
            .WithName("listCaseControl").RequireFeature(module).RequirePermission(OnboardingPermissions.CaseManage)
            .WithSummary("Незавершені кроки, строки й документи справ прийому та звільнення.")
            .WithDescription(
                "Рядки прийому — за onboarding.case.manage, рядки звільнення — за offboarding.case.manage і тоглом offboarding, у межах області дозволу. Види " +
                "проблем (issue): overdue, approval, documents, settlement, archive; без issue — усі справи хоча б з однією проблемою. Власна справа користувача " +
                "не показується. Причин звільнення, рекомендацій, коментарів і відповідей анкет у відповіді немає.");

        g.MapGet("/tasks", (string? scope, string? status, bool? overdue, string? cursor, int? limit, IDispatcher d, CancellationToken ct) =>
            {
                if (scope is not (null or "mine")) throw new AppException("invalid_scope", "Область має бути mine.", 400);
                return d.Query(new ListMyTasksQuery(status, overdue, cursor, limit ?? 25), ct);
            })
            .WithName("listOnboardingTasks").RequireFeature(module).RequirePermission(OnboardingPermissions.TaskExecute);

        // ---- Контрольні точки, анкети, рішення ----
        g.MapGet("/cases/{id:guid}/checkpoints", (Guid id, IDispatcher d, CancellationToken ct) => d.Query(new GetCheckpointsQuery(id), ct))
            .WithName("getOnboardingCheckpoints").RequireFeature(module).RequireFeature(probation).RequirePermission(OnboardingPermissions.CaseRead);

        g.MapPost("/checkpoints/{id:guid}/meeting", (Guid id, MeetingRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new MarkMeetingCommand(id, body.HeldAt, body.Comment), ct))
            .WithName("markOnboardingMeeting").RequireFeature(module).RequireFeature(probation).RequirePermission(OnboardingPermissions.CheckpointRespond);

        g.MapGet("/forms/{code}", (string code, IDispatcher d, CancellationToken ct) => d.Query(new GetFormQuery(code), ct))
            .WithName("getOnboardingForm").RequireFeature(module).RequireFeature(probation).RequirePermission(OnboardingPermissions.CheckpointRespond);

        g.MapPost("/checkpoints/{id:guid}/responses", (Guid id, SubmitResponseRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new SubmitResponseCommand(id, body.FormCode, body.Answers, body.Comment, body.OnPaper ?? false), ct))
            .WithName("submitOnboardingResponse").RequireFeature(module).RequireFeature(probation).RequirePermission(OnboardingPermissions.CheckpointRespond);

        g.MapGet("/cases/{id:guid}/responses", (Guid id, IDispatcher d, CancellationToken ct) => d.Query(new GetFeedbackQuery(id), ct))
            .WithName("getOnboardingFeedback").RequireFeature(module).RequireFeature(probation).RequirePermission(OnboardingPermissions.CaseRead);

        g.MapPost("/cases/{id:guid}/probation-decision", (Guid id, ProbationDecisionRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new DecideProbationCommand(id, body.Decision, body.NewEndDate, body.Readiness, body.Comment), ct))
            .WithName("decideOnboardingProbation").RequireFeature(module).RequireFeature(probation).RequirePermission(OnboardingPermissions.ProbationDecide);

        g.MapPost("/cases/{id:guid}/probation-decision/ack", (Guid id, AckRequest? body, IDispatcher d, CancellationToken ct) =>
                d.Send(new AcknowledgeDecisionCommand(id, body?.FileId), ct))
            .WithName("acknowledgeOnboardingDecision").RequireFeature(module).RequireFeature(probation).RequirePermission(OnboardingPermissions.ProbationAck);

        g.MapPost("/cases/{id:guid}/probation-decision/reset", (Guid id, IDispatcher d, CancellationToken ct) =>
                d.Send(new ResetDecisionCommand(id), ct))
            .WithName("resetOnboardingDecision").RequireFeature(module).RequireFeature(probation).RequirePermission(OnboardingPermissions.CaseManage);

        // ---- «Мій план» ----
        g.MapGet("/my", (IDispatcher d, CancellationToken ct) => d.Query(new GetMyPlanQuery(), ct))
            .WithName("getMyOnboardingPlan").RequireFeature(module).RequireFeature(cabinet).RequirePermission(OnboardingPermissions.MyPlan);

        g.MapGet("/my/mentees", (IDispatcher d, CancellationToken ct) => d.Query(new ListMenteesQuery(), ct))
            .WithName("listMyMentees").RequireFeature(module).RequireFeature(cabinet).RequirePermission(OnboardingPermissions.MyPlan);

        // ---- Шаблони, матриця, довідник ----
        // Шаблони обох процесів: ?process=offboarding — шаблони звільнення (лише за тоглом offboarding), за замовчуванням — прийом.
        g.MapGet("/templates", async (bool? includeArchived, string? process, IFeatureToggles toggles, IDispatcher d, CancellationToken ct) =>
            {
                await EnsureProcess(process, toggles, ct);
                return await d.Query(new ListTemplatesQuery(includeArchived ?? false, process ?? TemplateProcesses.Onboarding), ct);
            })
            .WithName("listOnboardingTemplates").RequireFeature(module).RequirePermission(OnboardingPermissions.TemplateRead);

        g.MapPost("/templates", async (SaveTemplateRequest body, string? process, IFeatureToggles toggles, IDispatcher d, CancellationToken ct) =>
            {
                var kind = process ?? body.Process ?? TemplateProcesses.Onboarding;
                await EnsureProcess(kind, toggles, ct);
                var result = await d.Send(new SaveTemplateCommand(null, body.Name ?? "", body.PositionId, body.DepartmentId, body.Items ?? [], kind), ct);
                return TypedResults.Created($"/api/v1/onboarding/templates/{result.Id}", result);
            })
            .WithName("createOnboardingTemplate").RequireFeature(module).RequirePermission(OnboardingPermissions.TemplateManage);

        g.MapGet("/templates/{id:guid}", (Guid id, IDispatcher d, CancellationToken ct) => d.Query(new GetTemplateQuery(id), ct))
            .WithName("getOnboardingTemplate").RequireFeature(module).RequirePermission(OnboardingPermissions.TemplateRead);

        g.MapPut("/templates/{id:guid}", async (Guid id, SaveTemplateRequest body, string? process, IFeatureToggles toggles, IDispatcher d, CancellationToken ct) =>
            {
                var kind = process ?? body.Process ?? TemplateProcesses.Onboarding;
                await EnsureProcess(kind, toggles, ct);
                return await d.Send(new SaveTemplateCommand(id, body.Name ?? "", body.PositionId, body.DepartmentId, body.Items ?? [], kind), ct);
            })
            .WithName("updateOnboardingTemplate").RequireFeature(module).RequirePermission(OnboardingPermissions.TemplateManage);

        g.MapPost("/templates/{id:guid}/archive", (Guid id, IDispatcher d, CancellationToken ct) => d.Send(new ArchiveTemplateCommand(id), ct))
            .WithName("archiveOnboardingTemplate").RequireFeature(module).RequirePermission(OnboardingPermissions.TemplateManage);

        // ---- Пропозиції керівника до шаблонів (БВ-3, Q-370) ----
        var proposals = OnboardingModule.TemplateProposalsFeature.Key;
        g.MapGet("/template-proposals/base", (Guid departmentId, Guid? positionId, IDispatcher d, CancellationToken ct) => d.Query(new GetProposalBaseQuery(departmentId, positionId), ct))
            .WithName("getTemplateProposalBase").RequireFeature(module).RequireFeature(proposals).RequirePermission(OnboardingPermissions.TemplatePropose);

        g.MapGet("/template-proposals", (string? status, IDispatcher d, CancellationToken ct) => d.Query(new ListTemplateProposalsQuery(status), ct))
            .WithName("listTemplateProposals").RequireFeature(module).RequireFeature(proposals)
            .RequireAnyPermission(OnboardingPermissions.TemplatePropose, OnboardingPermissions.TemplateManage);

        g.MapPost("/template-proposals", (CreateTemplateProposalRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new CreateTemplateProposalCommand(body.DepartmentId, body.PositionId, body.Comment ?? "", body.Items ?? []), ct))
            .WithName("createTemplateProposal").RequireFeature(module).RequireFeature(proposals).RequirePermission(OnboardingPermissions.TemplatePropose);

        g.MapGet("/template-proposals/{id:guid}", (Guid id, IDispatcher d, CancellationToken ct) => d.Query(new GetTemplateProposalQuery(id), ct))
            .WithName("getTemplateProposal").RequireFeature(module).RequireFeature(proposals)
            .RequireAnyPermission(OnboardingPermissions.TemplatePropose, OnboardingPermissions.TemplateManage);

        g.MapPost("/template-proposals/{id:guid}/accept", (Guid id, DecideTemplateProposalRequest? body, IDispatcher d, CancellationToken ct) =>
                d.Send(new DecideTemplateProposalCommand(id, true, body?.Comment, body?.CurrentStamp), ct))
            .WithName("acceptTemplateProposal").RequireFeature(module).RequireFeature(proposals).RequirePermission(OnboardingPermissions.TemplateManage);

        g.MapPost("/template-proposals/{id:guid}/reject", (Guid id, DecideTemplateProposalRequest? body, IDispatcher d, CancellationToken ct) =>
                d.Send(new DecideTemplateProposalCommand(id, false, body?.Comment, null), ct))
            .WithName("rejectTemplateProposal").RequireFeature(module).RequireFeature(proposals).RequirePermission(OnboardingPermissions.TemplateManage);

        g.MapPost("/template-proposals/{id:guid}/withdraw", (Guid id, IDispatcher d, CancellationToken ct) => d.Send(new WithdrawTemplateProposalCommand(id), ct))
            .WithName("withdrawTemplateProposal").RequireFeature(module).RequireFeature(proposals).RequirePermission(OnboardingPermissions.TemplatePropose);

        g.MapGet("/access-matrix", (IDispatcher d, CancellationToken ct) => d.Query(new GetAccessMatrixQuery(), ct))
            .WithName("getOnboardingAccessMatrix").RequireFeature(module).RequirePermission(OnboardingPermissions.TemplateRead);

        g.MapGet("/reference", (IDispatcher d, CancellationToken ct) => d.Query(new GetReferenceQuery(), ct))
            .WithName("getOnboardingReference").RequireFeature(module).RequirePermission(OnboardingPermissions.CaseRead);

        OffboardingEndpoints.Map(api);
    }
}
