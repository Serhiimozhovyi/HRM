using System.Text.Json;
using Hrm.Modules.AiTasks.Contracts;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Recruiting.Application;
using Hrm.Modules.Recruiting.Application.Ai;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Platform.Domain;
using Hrm.Platform.Idempotency;
using Microsoft.AspNetCore.Mvc;
using Hrm.Platform.Messaging;
using Hrm.Platform.Modules;
using Hrm.Platform.Security;

namespace Hrm.Modules.Recruiting.Endpoints;

public sealed record CreateRequisitionRequest(Guid StaffingUnitId, int Headcount, JsonElement? Fields);
public sealed record DecisionRequest(string? Comment);
public sealed record EditRequisitionRequest(int Version, int Headcount, JsonElement? Fields);
public sealed record RequisitionTemplateRequest(string Name, JsonElement? Fields, bool IsActive = true);

public sealed record InterviewRequest(
    string Kind, string Format, string? Place, string? Note, DateTimeOffset StartsAt, DateTimeOffset EndsAt, IReadOnlyList<Guid>? ParticipantIds,
    bool NotifyCandidate = true, bool IgnoreConflicts = false)
{
    internal InterviewInput Input() => new(Kind, Format, Place, Note, StartsAt, EndsAt, ParticipantIds ?? [], NotifyCandidate, IgnoreConflicts);
}
public sealed record CancelInterviewRequest(string? Reason);
public sealed record CompleteInterviewRequest(bool Attended);

public sealed record CreateCandidateRequest(
    string FullName, string? Email, IReadOnlyList<string>? Phones, string? City, string SourceCode, DateOnly ConsentGivenOn);
public sealed record UpdateCandidateRequest(string FullName, string? Email, IReadOnlyList<string>? Phones, string? City);
public sealed record MatchCandidatesRequest(string? FullName, string? Email, IReadOnlyList<string>? Phones);
public sealed record MergeCandidateRequest(Guid SourceId);
public sealed record ApplyRequest(Guid CandidateId, bool? SendLetter);
public sealed record ApplyByContactRequest(string? Email, string? Phone, bool? SendLetter);
public sealed record MoveRequest(string Stage, string? Comment, bool? SendLetter, string? RejectReason, int? Version = null);
public sealed record ScorecardRequest(string? Stage, Dictionary<string, int>? Scores, string Recommendation, string? Comment);
public sealed record CommentRequest(string Text);
public sealed record ApplicationDecisionRequest(string Decision, string? Comment);
public sealed record SecurityCheckRequest(string Conclusion, string? Comment);
public sealed record SubmitOfferRequest(uint? RowVersion);
public sealed record OfferDecisionRequest(Guid StepId, bool Approve, string? Comment);
public sealed record OfferRulesRequest(bool? HrbpApproval = null, bool? OfferRequired = null);
public sealed record SendOfferRequest(bool SendLetter, uint? RowVersion);
public sealed record OfferResponseRequest(bool Accepted, string? Reason, uint? RowVersion, string? ReasonKind = null);
public sealed record OfferSalaryRequest([property: Sensitive] decimal SalaryAmount, uint? RowVersion);
public sealed record EnterReserveRequest(string? Mode);
public sealed record LeaveReserveRequest([property: Sensitive] string? Reason);
public sealed record OfferRequest(
    string? PositionName, DateOnly? StartDate, decimal? SalaryAmount, string? SalaryCurrency, int? ProbationMonths,
    string? Conditions, DateOnly? RespondBy, uint? RowVersion, bool? ClearSalary = null);
public sealed record AcceptPsychConclusionResponsibilityRequest(Guid AssessmentId, int Revision);
public sealed record AdvertSalaryRequest(decimal? Min, decimal? Max, string? Note);
public sealed record RecordingConsentRequest(string Consent, DateOnly On, string? Method);
public sealed record TranscriptRequest(string Text);
public sealed record PublishVacancyRequest(IReadOnlyList<string>? Sites, string Text);
public sealed record PublicationRequest(string Site, string Url, DateOnly PublishedOn);
public sealed record ResumeParseRequest(Guid FileId);
public sealed record ApplyResumeParseRequest(IReadOnlyList<ItemDecisionDto>? Fields, IReadOnlyList<ItemDecisionDto>? Profile);
public sealed record ProfileRequest(
    string? Summary, decimal? TotalExperienceYears, IReadOnlyList<string>? Skills, IReadOnlyList<LanguageItem>? Languages,
    IReadOnlyList<ExperienceItem>? Experience, IReadOnlyList<EducationItem>? Education);
public sealed record StartShortlistRequest(IReadOnlyList<string>? Stages);
public sealed record ShortlistDecisionsRequest(IReadOnlyList<ShortlistDecisionItem> Items);
public sealed record ShortlistRequest(bool Shortlisted);
public sealed record StartQuestionsRequest(Guid? ApplicationId);
public sealed record QuestionSetRequest(
    IReadOnlyList<QuestionItem>? Questions, IReadOnlyList<CriterionItem>? Criteria, Guid? AiTaskId, IReadOnlyList<QuestionDecisionItem>? Decisions);

public sealed record StageRequest(string Name, int? SlaDays, bool HasLetter, bool NotifyManager, uint? Version = null);
public sealed record StageOrderRequest(IReadOnlyList<string> Codes);
public sealed record StageActiveRequest(bool IsActive, uint? Version = null);

internal static class RecruitingEndpoints
{
    public static void Map(IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/recruiting").WithTags("Recruiting");
        // У кеші браузера чи проксі даних кандидатів бути не повинно (як у HR Admin і Psychology).
        g.AddEndpointFilter(async (ctx, next) =>
        {
            ctx.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(ctx);
        });
        var feature = RecruitingModule.RequisitionsFeature.Key;

        g.MapGet("/requisitions", (string? cursor, int? limit, string? status, IDispatcher d, CancellationToken ct) =>
                d.Query(new ListRequisitionsQuery(cursor, limit ?? 25, status), ct))
            .WithName("listRequisitions")
            .RequireFeature(feature)
            .RequirePermission(RecruitingPermissions.RequisitionRead);

        g.MapGet("/requisitions/{id:guid}", (Guid id, IDispatcher d, CancellationToken ct) =>
                d.Query(new GetRequisitionQuery(id), ct))
            .WithName("getRequisition")
            .RequireFeature(feature)
            .RequirePermission(RecruitingPermissions.RequisitionRead);

        g.MapPost("/requisitions", async (CreateRequisitionRequest body, IDispatcher d, CancellationToken ct) =>
            {
                var result = await d.Send(new CreateRequisitionCommand(body.StaffingUnitId, body.Headcount, body.Fields), ct);
                return TypedResults.Created($"/api/v1/recruiting/requisitions/{result.Id}", result);
            })
            .WithName("createRequisition")
            .RequireFeature(feature)
            .RequirePermission(RecruitingPermissions.RequisitionCreate);

        g.MapPost("/requisitions/{id:guid}/submit", (Guid id, IDispatcher d, CancellationToken ct) =>
                d.Send(new SubmitRequisitionCommand(id), ct))
            .WithName("submitRequisition")
            .RequireFeature(feature)
            .RequirePermission(RecruitingPermissions.RequisitionSubmit);

        g.MapPost("/requisitions/{id:guid}/approve", (Guid id, DecisionRequest? body, IDispatcher d, CancellationToken ct) =>
                d.Send(new ApproveRequisitionCommand(id, body?.Comment), ct))
            .WithName("approveRequisition")
            .RequireFeature(feature)
            .RequirePermission(RecruitingPermissions.RequisitionApprove);

        g.MapPost("/requisitions/{id:guid}/reject", (Guid id, DecisionRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new RejectRequisitionCommand(id, body.Comment ?? ""), ct))
            .WithName("rejectRequisition")
            .RequireFeature(feature)
            .RequirePermission(RecruitingPermissions.RequisitionApprove);

        g.MapPut("/requisitions/{id:guid}", (Guid id, EditRequisitionRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new EditRequisitionCommand(id, body.Version, body.Headcount, body.Fields), ct))
            .WithName("editRequisition")
            .WithDescription("Змінити чернетку або повернуту заявку (БВ-2). version — версія, яку бачив користувач: 409 requisition_version_conflict, якщо зміст уже змінили.")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireFeature(feature)
            .RequirePermission(RecruitingPermissions.RequisitionCreate);

        g.MapPost("/requisitions/{id:guid}/return", (Guid id, DecisionRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new ReturnRequisitionCommand(id, body.Comment ?? ""), ct))
            .WithName("returnRequisition")
            .WithDescription("Повернути подану заявку на доопрацювання з обов'язковим коментарем; автор змінює її й подає повторно.")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireFeature(feature)
            .RequirePermission(RecruitingPermissions.RequisitionApprove);

        g.MapGet("/requisitions/{id:guid}/versions", (Guid id, IDispatcher d, CancellationToken ct) => d.Query(new RequisitionVersionsQuery(id), ct))
            .WithName("listRequisitionVersions")
            .RequireFeature(feature)
            .RequirePermission(RecruitingPermissions.RequisitionRead);

        g.MapGet("/requisition-templates", (bool? includeInactive, IDispatcher d, CancellationToken ct) =>
                d.Query(new ListRequisitionTemplatesQuery(includeInactive ?? false), ct))
            .WithName("listRequisitionTemplates")
            .RequireFeature(feature)
            .RequirePermission(RecruitingPermissions.RequisitionCreate);

        g.MapPost("/requisition-templates", async (RequisitionTemplateRequest body, IDispatcher d, CancellationToken ct) =>
            {
                var result = await d.Send(new SaveRequisitionTemplateCommand(null, body.Name, body.Fields, body.IsActive), ct);
                return TypedResults.Created($"/api/v1/recruiting/requisition-templates/{result.Id}", result);
            })
            .WithName("createRequisitionTemplate")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireFeature(feature)
            .RequirePermission(RecruitingPermissions.RequisitionApprove);

        g.MapPut("/requisition-templates/{id:guid}", (Guid id, RequisitionTemplateRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new SaveRequisitionTemplateCommand(id, body.Name, body.Fields, body.IsActive), ct))
            .WithName("updateRequisitionTemplate")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireFeature(feature)
            .RequirePermission(RecruitingPermissions.RequisitionApprove);

        g.MapGet("/requisitions/advert-salary-queue", (IDispatcher d, CancellationToken ct) => d.Query(new AdvertSalaryQueueQuery(), ct))
            .WithName("getAdvertSalaryQueue")
            .WithDescription(
                "Черга «Заявки без вилки в моїй області» (Q-282, рішення Сергія 2026-12-14): подані й погоджені заявки без мінімуму й максимуму вилки " +
                "в підрозділах org.salary.read, де користувач може змінити вилку (C&B і HR-адміністратор — увесь підрозділ, керівник найму — свої). " +
                "Лише посада, підрозділ і дата; без кандидатів, опису, автора й окладу. Без org.salary.read — 403.")
            .RequireFeature(feature)
            .RequirePermission(OrgPermissionCodes.SalaryRead);

        g.MapPut("/requisitions/{id:guid}/advert-salary", (Guid id, AdvertSalaryRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new SetAdvertSalaryCommand(id, body.Min, body.Max, body.Note), ct))
            .WithName("setRequisitionAdvertSalary")
            .WithDescription(
                "Вилка окладу для оголошення (Q-282): мінімум, максимум (обидва необов'язкові, мінімум ≤ максимуму) і примітка до 200 символів. " +
                "PUT повністю замінює значення: поле, якого немає в тілі або яке null, очищується. " +
                "Змінюють C&B і HR-адміністратор (org.salary.read на підрозділ заявки) та керівник найму лише своєї заявки (автор або керівник " +
                "штатної одиниці); інший керівник — 403 not_vacancy_manager, без org.salary.read — 403. Вилку бачать усі читачі " +
                "заявки й вакансії, вона потрапляє в текст публікації; точний оклад лишається закритим. 409 requisition_invalid_status — заявку відхилено.")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireFeature(feature)
            .RequirePermission(OrgPermissionCodes.SalaryRead);

        g.MapGet("/vacancies", (IDispatcher d, CancellationToken ct) => d.Query(new ListVacanciesQuery(), ct))
            .WithName("listVacancies")
            .RequireFeature(feature)
            .RequirePermission(RecruitingPermissions.VacancyRead);

        MapCandidates(g);
        MapAi(g);
        MapInterviews(g);
        MapRecordings(g);
        MapJobBoards(g);
    }

    private static void MapRecordings(RouteGroupBuilder root)
    {
        const long maxUpload = RecordingFileOwner.MaxBytes + 1024 * 1024;
        var g = root.MapGroup("/interviews/{id:guid}/recording").RequireFeature(RecruitingModule.CandidatesFeature.Key)
            .RequireFeature(RecruitingModule.InterviewsFeature.Key).RequireFeature(RecruitingModule.InterviewRecordingFeature.Key);

        g.MapGet("", (Guid id, IDispatcher d, CancellationToken ct) => d.Query(new GetInterviewRecordingQuery(id), ct))
            .WithName("getInterviewRecording")
            .WithDescription("Згода кандидата й стан запису без вмісту. Бачать ті, хто керує співбесідою, її учасники й організатор; решта — 404.")
            .RequirePermission(RecruitingPermissions.CandidateRead);

        g.MapGet("/content", (Guid id, IDispatcher d, CancellationToken ct) => d.Query(new GetInterviewRecordingContentQuery(id), ct))
            .WithName("getInterviewRecordingContent")
            .WithDescription("Розшифровка й огляд AI; перегляд іде в журнал доступу. Сам файл — GET /files/{id}.")
            .RequirePermission(RecruitingPermissions.CandidateRead);

        g.MapPut("/consent", (Guid id, RecordingConsentRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new SetRecordingConsentCommand(id, body.Consent, body.On, body.Method), ct))
            .WithName("setRecordingConsent")
            .WithDescription("Відповідь кандидата: given, refused, withdrawn. Відмова чи відкликання одразу закриває доступ до запису й стирає його.")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequirePermission(RecruitingPermissions.ApplicationMove);

        g.MapPost("", async (Guid id, IFormFile? file, IDispatcher d, CancellationToken ct) =>
            {
                if (file is null || file.Length == 0) throw new AppException("file_missing", "Додайте файл у полі «file».", 400);
                await using var stream = file.OpenReadStream();
                return await d.Send(new UploadRecordingCommand(id, stream, file.FileName, file.ContentType), ct);
            })
            .WithName("uploadInterviewRecording")
            .WithDescription("Файл запису: mp3, m4a, ogg, wav, webm, mp4 до 60 МБ. 409 recording_consent_required — немає згоди кандидата.")
            .WithMetadata(new RequestSizeLimitAttribute(maxUpload), new RequestFormLimitsAttribute { MultipartBodyLengthLimit = maxUpload })
            .DisableAntiforgery()
            .Accepts<IFormFile>("multipart/form-data")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequirePermission(RecruitingPermissions.ApplicationMove);

        g.MapPost("/fetch", (Guid id, IDispatcher d, CancellationToken ct) => d.Send(new FetchRecordingCommand(id), ct))
            .WithName("fetchInterviewRecording").ProducesProblem(StatusCodes.Status409Conflict)
            .RequirePermission(RecruitingPermissions.ApplicationMove);

        g.MapPut("/transcript", (Guid id, TranscriptRequest body, IDispatcher d, CancellationToken ct) => d.Send(new SetTranscriptCommand(id, body.Text), ct))
            .WithName("setInterviewTranscript").ProducesProblem(StatusCodes.Status409Conflict)
            .RequirePermission(RecruitingPermissions.ApplicationMove);

        g.MapDelete("", (Guid id, IDispatcher d, CancellationToken ct) => d.Send(new DeleteRecordingCommand(id), ct))
            .WithName("deleteInterviewRecording").RequirePermission(RecruitingPermissions.ApplicationMove);

        g.MapPost("/ai/review", async (Guid id, IDispatcher d, CancellationToken ct) =>
                TypedResults.Accepted((string?)null, await d.Send(new StartInterviewReviewCommand(id), ct)))
            .WithName("startInterviewReview").ProducesProblem(StatusCodes.Status409Conflict)
            .RequireFeature(AiFeatureKeys.Tasks).RequireFeature(RecruitingModule.AiInterviewReviewFeature.Key)
            .RequirePermission(RecruitingPermissions.AiRequest);
    }

    private static void MapJobBoards(RouteGroupBuilder root)
    {
        var g = root.MapGroup("").RequireFeature(RecruitingModule.CandidatesFeature.Key).RequireFeature(RecruitingModule.JobBoardsFeature.Key);

        g.MapGet("/job-boards", (IDispatcher d, CancellationToken ct) => d.Query(new ListJobBoardsQuery(), ct))
            .WithName("listJobBoards").RequirePermission(RecruitingPermissions.VacancyRead);

        g.MapPost("/vacancies/{id:guid}/publications/publish", async (Guid id, PublishVacancyRequest body, IDispatcher d, CancellationToken ct) =>
                TypedResults.Accepted((string?)null, await d.Send(new PublishVacancyCommand(id, body.Sites ?? [], body.Text), ct)))
            .WithName("publishVacancy")
            .WithDescription("Поставити оголошення в чергу на підключені сайти. 409 publication_exists — на сайті вже є чинне оголошення цієї вакансії.")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequirePermission(RecruitingPermissions.PublicationWrite);

        g.MapPost("/vacancies/{id:guid}/publications/{publicationId:guid}/retry", (Guid id, Guid publicationId, IDispatcher d, CancellationToken ct) =>
                d.Send(new ChangePublicationCommand(id, publicationId, false), ct))
            .WithName("retryPublication").ProducesProblem(StatusCodes.Status409Conflict)
            .RequirePermission(RecruitingPermissions.PublicationWrite);

        g.MapPost("/vacancies/{id:guid}/publications/{publicationId:guid}/close", (Guid id, Guid publicationId, IDispatcher d, CancellationToken ct) =>
                d.Send(new ChangePublicationCommand(id, publicationId, true), ct))
            .WithName("closePublication").ProducesProblem(StatusCodes.Status409Conflict)
            .RequirePermission(RecruitingPermissions.PublicationWrite);
    }

    private static void MapInterviews(RouteGroupBuilder root)
    {
        var g = root.MapGroup("").RequireFeature(RecruitingModule.CandidatesFeature.Key).RequireFeature(RecruitingModule.InterviewsFeature.Key);

        g.MapGet("/interviews", (DateOnly? from, DateOnly? to, bool? mine, string? status, Guid? applicationId, IDispatcher d, CancellationToken ct) =>
                d.Query(new ListInterviewsQuery(from, to, mine ?? false, status, applicationId), ct))
            .WithName("listInterviews")
            .WithDescription("Співбесіди видимих заявок за датами (Київ), до 500; mine — де користувач учасник або організатор.")
            .RequirePermission(RecruitingPermissions.CandidateRead);

        g.MapGet("/applications/{id:guid}/interview-options",
                (Guid id, DateOnly? from, int? days, int? minutes, Guid[]? participantIds, Guid? except, IDispatcher d, CancellationToken ct) =>
                    d.Query(new InterviewOptionsQuery(id, from, days ?? 7, minutes ?? 60, participantIds is { Length: > 0 } ? participantIds : null, except), ct))
            .WithName("getInterviewOptions")
            .WithDescription("Кого можна запросити й вільні слоти: робочі години буднів без інших співбесід учасників і кандидата та без днів відсутності. except — співбесіда, яку переносять.")
            .RequirePermission(RecruitingPermissions.ApplicationMove);

        g.MapPost("/applications/{id:guid}/interviews", async (Guid id, InterviewRequest body, IDispatcher d, CancellationToken ct) =>
            {
                var result = await d.Send(new PlanInterviewCommand(id, body.Input()), ct);
                return TypedResults.Created($"/api/v1/recruiting/interviews/{result.Id}", result);
            })
            .WithName("planInterview")
            .WithDescription("Призначити співбесіду. 409 interview_conflict — хтось зайнятий чи відсутній; повторити з ignoreConflicts, якщо це свідоме рішення.")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequirePermission(RecruitingPermissions.ApplicationMove);

        g.MapPut("/interviews/{id:guid}", (Guid id, InterviewRequest body, IDispatcher d, CancellationToken ct) => d.Send(new MoveInterviewCommand(id, body.Input()), ct))
            .WithName("moveInterview").ProducesProblem(StatusCodes.Status409Conflict)
            .RequirePermission(RecruitingPermissions.ApplicationMove);

        g.MapPost("/interviews/{id:guid}/cancel", (Guid id, CancelInterviewRequest body, IDispatcher d, CancellationToken ct) => d.Send(new CancelInterviewCommand(id, body.Reason), ct))
            .WithName("cancelInterview").ProducesProblem(StatusCodes.Status409Conflict)
            .RequirePermission(RecruitingPermissions.ApplicationMove);

        g.MapPost("/interviews/{id:guid}/complete", (Guid id, CompleteInterviewRequest body, IDispatcher d, CancellationToken ct) => d.Send(new CompleteInterviewCommand(id, body.Attended), ct))
            .WithName("completeInterview").ProducesProblem(StatusCodes.Status409Conflict)
            .RequirePermission(RecruitingPermissions.ApplicationMove);

        g.MapGet("/interviews/{id:guid}/calendar", async (Guid id, IDispatcher d, CancellationToken ct) =>
                TypedResults.File(System.Text.Encoding.UTF8.GetBytes(await d.Query(new InterviewCalendarQuery(id), ct)), "text/calendar; charset=utf-8", "interview.ics"))
            .WithName("getInterviewCalendar")
            .Produces<byte[]>(StatusCodes.Status200OK, "application/octet-stream")
            .RequirePermission(RecruitingPermissions.CandidateRead);
    }

    private static void MapCandidates(RouteGroupBuilder g)
    {
        var feature = RecruitingModule.CandidatesFeature.Key;
        // 20 МБ — ліміт Settings files.max-bytes; +1 МБ на службові частини multipart.
        const long maxUpload = 21L * 1024 * 1024;

        g.MapGet("/stages", (IDispatcher d, CancellationToken ct) => d.Query(new ListStagesQuery(), ct))
            .WithName("listStages").RequireFeature(feature).RequirePermission(RecruitingPermissions.CandidateRead);

        var stageSettings = RecruitingModule.StageSettingsFeature.Key;
        g.MapGet("/stages/settings", (IDispatcher d, CancellationToken ct) => d.Query(new StageSettingsQuery(), ct))
            .WithName("getStageSettings")
            .WithDescription("Усі етапи воронки разом із вимкненими, з кількістю активних кандидатів і межами зміни (БВ-10). Етапи спільні для компанії: " +
                             "потрібна область «вся компанія», інакше 403 stage_settings_forbidden.")
            .RequireFeature(stageSettings).RequirePermission(SettingDefinition.HrPolicyPermission);

        g.MapPost("/stages", (StageRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new SaveStageCommand(null, body.Name, body.SlaDays, body.HasLetter, body.NotifyManager, null), ct))
            .WithName("createStage")
            .WithDescription("Додає власний етап перед офером; місце змінює PUT /stages/order. 409 stage_name_taken.")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireFeature(stageSettings).RequirePermission(SettingDefinition.HrPolicyPermission);

        g.MapPut("/stages/order", (StageOrderRequest body, IDispatcher d, CancellationToken ct) => d.Send(new OrderStagesCommand(body.Codes), ct))
            .WithName("orderStages")
            .WithDescription("Порядок усіх робочих етапів разом із вимкненими, без найму й відмови. 422 stage_order_invalid — порушено сталий порядок; " +
                             "409 stage_list_changed — перелік етапів уже інший.")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireFeature(stageSettings).RequirePermission(SettingDefinition.HrPolicyPermission);

        g.MapPut("/stages/{code}", (string code, StageRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new SaveStageCommand(code, body.Name, body.SlaDays, body.HasLetter, body.NotifyManager, body.Version), ct))
            .WithName("updateStage")
            .WithDescription("Назва, строк, лист кандидату й сповіщення керівника. Новий строк діє для кандидатів, які перейдуть на етап після зміни. " +
                             "409 — етап змінив хтось інший або назва зайнята.")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireFeature(stageSettings).RequirePermission(SettingDefinition.HrPolicyPermission);

        g.MapPut("/stages/{code}/active", (string code, StageActiveRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new SwitchStageCommand(code, body.IsActive, body.Version), ct))
            .WithName("switchStage")
            .WithDescription("Вмикає чи вимикає етап. 409 stage_required — етап потрібен системі; 409 stage_in_use — на етапі є активні кандидати.")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireFeature(stageSettings).RequirePermission(SettingDefinition.HrPolicyPermission);

        g.MapGet("/analytics", (DateOnly? from, DateOnly? to, Guid? departmentId, Guid? vacancyId, Guid? recruiterId, IDispatcher d, CancellationToken ct) =>
                d.Query(new RecruitingAnalyticsQuery(from, to, departmentId, vacancyId, recruiterId), ct))
            .WithName("getRecruitingAnalytics")
            .WithDescription("Аналітика підбору за період (Київ, включно; без дат — останні 90 днів): підсумок, воронка з конверсією й тривалістю етапів, джерела, " +
                             "активність рекрутерів, вакансії з рішеннями керівника. Лише видимі користувачу найми, без ПІБ кандидатів.")
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .RequireFeature(feature).RequirePermission(RecruitingPermissions.CandidateRead);

        g.MapGet("/analytics/offers", (DateOnly? from, DateOnly? to, Guid? departmentId, IDispatcher d, CancellationToken ct) =>
                d.Query(new OffersReportQuery(from, to, departmentId), ct))
            .WithName("getOffersReport")
            .WithDescription("Звіт «Офери» (Q-342): офери, подані на погодження в періоді, — прийняті, відмови з видами причин, середній час від подання до відповіді, " +
                             "за підрозділами. Без сум, ПІБ і тексту причин. Частка, середній час і причини не рахуються для груп, менших за platform.analytics-min-group; кількості видно завжди. " +
                             "Керівник найму — лише свої вакансії.")
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .RequireFeature(feature).RequireFeature(RecruitingModule.OfferFeature.Key)
            .RequirePermission(RecruitingPermissions.CandidateRead).RequirePermission(RecruitingPermissions.OfferRead);

        g.MapGet("/sources", (IDispatcher d, CancellationToken ct) => d.Query(new ListSourcesQuery(), ct))
            .WithName("listSources").RequireFeature(feature).RequirePermission(RecruitingPermissions.CandidateRead);

        // Застарілий: рядок пошуку в URL потрапляє в журнали проксі й історію браузера. Видалимо, коли фронтенд перейде на searchCandidates.
        g.MapGet("/candidates", (string? search, string? cursor, int? limit, IDispatcher d, CancellationToken ct) =>
                d.Query(new ListCandidatesQuery(search, cursor, limit ?? 25), ct))
            .WithName("listCandidates").RequireFeature(feature).RequirePermission(RecruitingPermissions.CandidateRead)
            .WithMetadata(new ObsoleteAttribute("Використовуйте POST /recruiting/candidates/search."));

        g.MapPost("/candidates/search", (CandidateSearchRequest body, IDispatcher d, CancellationToken ct) =>
                d.Query(new SearchCandidatesQuery(body), ct))
            .WithName("searchCandidates")
            .WithSummary("Пошук кандидатів: фільтри, рядок пошуку, сортування, keyset-сторінки, кількість і лічильники фасетів.")
            .WithDescription(
                "Рядок пошуку q (ПІБ, email, частина телефону від 5 цифр, номер кандидата чи найму, UUID) ходить лише в тілі. " +
                "include: total, facets. Лічильник варіанта фасета рахується з усіма фільтрами, крім фільтра цього самого поля; одиниця — кандидат, " +
                "тож сума лічильників по етапах може бути більшою за total. total і facets мають бюджет часу (1 с і 2 с): якщо не вклались, " +
                "поле null, а totalTimedOut чи facetsTimedOut — true; рядки сторінки повертаються завжди. sort.dir необов'язковий: " +
                "createdAt і number — desc, fullName і nextDueAt — asc. Коди помилок: search_too_short, cursor_invalid, validation.")
            .Produces<CandidateSearchResult>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .RequireFeature(feature).RequirePermission(RecruitingPermissions.CandidateRead);

        g.MapGet("/candidate-views", (bool? counts, IDispatcher d, CancellationToken ct) =>
                d.Query(new ListCandidateViewsQuery(counts ?? false), ct))
            .WithName("listCandidateViews")
            .WithDescription("Системні й особисті види списку кандидатів. counts=true додає кількість записів кожного виду на зараз " +
                             "(бюджет 300 мс на вид і 2 с на всі; якщо не вклався, count: null і countTimedOut: true, а після вичерпання загального бюджету " +
                             "решта видів отримує countTimedOut без підрахунку).")
            .RequireFeature(feature).RequirePermission(RecruitingPermissions.CandidateRead);

        g.MapPost("/candidate-views", async (CandidateViewRequest body, IDispatcher d, CancellationToken ct) =>
            {
                var result = await d.Send(new CreateCandidateViewCommand(body), ct);
                return TypedResults.Created($"/api/v1/recruiting/candidate-views/{result.Id}", result);
            })
            .WithName("createCandidateView")
            .WithDescription("Особистий вид (фільтр, сортування, колонки; рядок пошуку у вид не зберігається). Назва унікальна без урахування регістру. " +
                             "Коди помилок: views_limit, view_name_exists, validation.")
            .RequireFeature(feature).RequirePermission(RecruitingPermissions.CandidateRead);

        g.MapPut("/candidate-views/{id:guid}", (Guid id, CandidateViewRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new UpdateCandidateViewCommand(id, body), ct))
            .WithName("updateCandidateView")
            .WithDescription("Зміна особистого виду. Застаріла version — 409 concurrency; системний вид — 409 view_read_only; чужий — 404.")
            .RequireFeature(feature).RequirePermission(RecruitingPermissions.CandidateRead);

        g.MapDelete("/candidate-views/{id:guid}", async (Guid id, IDispatcher d, CancellationToken ct) =>
            {
                await d.Send(new DeleteCandidateViewCommand(id), ct);
                return TypedResults.NoContent();
            })
            .WithName("deleteCandidateView")
            .RequireFeature(feature).RequirePermission(RecruitingPermissions.CandidateRead);

        g.MapPost("/candidate-views/{id:guid}/copy", async (Guid id, IDispatcher d, CancellationToken ct) =>
            {
                var result = await d.Send(new CopyCandidateViewCommand(id), ct);
                return TypedResults.Created($"/api/v1/recruiting/candidate-views/{result.Id}", result);
            })
            .WithName("copyCandidateView")
            .WithDescription("Особиста копія виду (зокрема системного).")
            .RequireFeature(feature).RequirePermission(RecruitingPermissions.CandidateRead);

        g.MapPost("/candidates", async (CreateCandidateRequest body, [FromHeader(Name = IdempotencyEndpointExtensions.HeaderName)] string? idempotencyKey,
                IDispatcher d, CancellationToken ct) =>
            {
                var result = await d.Send(new CreateCandidateCommand(body.FullName, body.Email, body.Phones, body.City, body.SourceCode, body.ConsentGivenOn), ct);
                return TypedResults.Created($"/api/v1/recruiting/candidates/{result.Id}", result);
            })
            .WithName("createCandidate")
            .WithDescription(
                "Заголовок Idempotency-Key (необов'язковий) робить повтор безпечним: повтор повертає ту саму відповідь 201 із заголовком " +
                "Idempotency-Replayed: true і нічого не створює. 409 candidate_exists (з existingCandidateId, existingCandidateNumber і reasons) — " +
                "видимий кандидат уже є; 409 candidate_possible_duplicate — збіг лише з недоступною карткою, без даних. " +
                "Коди ключа: idempotency_key_invalid (400), idempotency_key_reused (422), idempotency_in_progress (409).")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .RequireFeature(feature).RequirePermission(RecruitingPermissions.CandidateWrite)
            .WithIdempotency(required: false);

        g.MapPost("/candidates/bulk", (CandidateBulkRequest body, [FromHeader(Name = IdempotencyEndpointExtensions.HeaderName)] string? idempotencyKey,
                IDispatcher d, CancellationToken ct) => d.Send(new RunCandidateBulkCommand(body), ct))
            .WithName("runCandidateBulkAction")
            .WithSummary("Масова дія над кандидатами: за списком id або за умовою фільтра, з результатом по кожному запису.")
            .WithDescription(
                "Заголовок Idempotency-Key обов'язковий (400 idempotency_key_required). action: add_to_vacancy (params.vacancyId), move_stage " +
                "(params.vacancyId, params.stage, для rejected — params.rejectReason), move_to_reserve (params.reserveMode: close_applications чи " +
                "keep_applications; режиму за замовчуванням немає, Q-117), leave_reserve (params.comment — причина, необов'язкова, до 500 символів; Q-120). selection: або ids, або умова (viewId, q, filter, excludeIds) з обов'язковою " +
                "expectedTotal: не збігається з сервером — 409 selection_changed з total, і нічого не змінюється. Понад recruiting.bulk-max (500, більше значення обрізається до 500) записів — " +
                "422 bulk_too_large з total. Кожен запис — окрема транзакція; відповідь 200 навіть при частковому успіху: items містить усі id з ok, " +
                "code (ok чи код помилки: not_found — для чужого й неіснуючого однаково, application_exists, application_not_found, application_same_stage, " +
                "application_not_active, vacancy_closed, candidate_already_merged, reject_reason_required, concurrent_update, already_in_reserve, not_in_reserve, " +
                "psych_single_move_required — move_stage на offer/hired заявки з переданою карткою психолога, однаково для будь-якого висновку й дозволів: " +
                "переводиться лише окремою дією в карті найму, psych_status_unavailable — Psychology недоступна); тексти " +
                "кодів — один раз у messages {code: текст}, щоб збережена для повтору відповідь не перевищувала 256 КБ. excludeIds — до 500 id. " +
                "У результаті немає ПІБ і контактів. Дозвіл дії: add_to_vacancy і резерв — recruiting.candidate.write, move_stage — " +
                "recruiting.application.move, резерв із close_applications — обидва (403 до обробки).")
            .Produces<BulkResultDto>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .RequireFeature(feature).RequireFeature(RecruitingModule.BulkFeature.Key).RequirePermission(RecruitingPermissions.CandidateRead)
            .WithIdempotency(required: true);

        g.MapGet("/bulk-operations/{id:guid}", (Guid id, IDispatcher d, CancellationToken ct) => d.Query(new GetCandidateBulkOperationQuery(id), ct))
            .WithName("getCandidateBulkOperation")
            .WithDescription("Підсумок масової операції (без рядків результату). Бачить автор і той, хто має audit.read.all; чужа й неіснуюча — однаковий 404.")
            .RequireFeature(feature).RequireFeature(RecruitingModule.BulkFeature.Key)
            .RequireAnyPermission(RecruitingPermissions.CandidateRead, GetCandidateBulkOperationHandler.AuditReadAll);

        g.MapGet("/candidates/{id:guid}", (Guid id, IDispatcher d, CancellationToken ct) => d.Query(new GetCandidateQuery(id), ct))
            .WithName("getCandidate").RequireFeature(feature).RequirePermission(RecruitingPermissions.CandidateRead);

        g.MapPut("/candidates/{id:guid}", (Guid id, UpdateCandidateRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new UpdateCandidateCommand(id, body.FullName, body.Email, body.Phones, body.City), ct))
            .WithName("updateCandidate")
            .WithDescription("Виправляє ПІБ, контакти й місто. 409 candidate_exists чи candidate_possible_duplicate — такі контакти вже має інша картка; 409 candidate_already_merged.")
            .RequireFeature(feature).RequirePermission(RecruitingPermissions.CandidateWrite);

        g.MapPost("/candidates/{id:guid}/reserve", (Guid id, EnterReserveRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new EnterReserveCommand(id, body.Mode), ct))
            .WithName("enterReserve")
            .WithDescription("Вносить кандидата в кадровий резерв. mode: keep_applications або close_applications (потрібне ще recruiting.application.move). Уже в резерві — без змін.")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireFeature(feature).RequirePermission(RecruitingPermissions.CandidateWrite);

        g.MapPost("/candidates/{id:guid}/reserve/leave", (Guid id, LeaveReserveRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new LeaveReserveCommand(id, body.Reason), ct))
            .WithName("leaveReserve")
            .WithDescription("Виводить кандидата з резерву (Q-120); причина необов'язкова, до 500 символів, потрапляє в історію резерву картки. Не в резерві — без змін.")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireFeature(feature).RequirePermission(RecruitingPermissions.CandidateWrite);

        g.MapGet("/candidates/{id:guid}/former-employee", (Guid id, IDispatcher d, CancellationToken ct) => d.Query(new GetFormerEmployeeQuery(id), ct))
            .WithName("getFormerEmployee")
            .WithDescription("Чи працював кандидат у компанії раніше (Q-72): точний збіг email з копією 1С. Без дат, причини звільнення й рекомендації; exitCaseId — лише тому, " +
                             "хто може відкрити справу. Потрібне recruiting.candidate.write або offboarding.reason.read, інакше 403. Показ — у журналі доступу.")
            .RequireFeature(feature).RequireFeature(RecruitingModule.FormerEmployeeFeature.Key).RequirePermission(RecruitingPermissions.CandidateRead);

        g.MapPost("/candidates/match", (MatchCandidatesRequest body, IDispatcher d, CancellationToken ct) =>
                d.Query(new MatchCandidatesQuery(body.FullName, body.Email, body.Phones), ct))
            .WithName("matchCandidates").RequireFeature(feature).RequirePermission(RecruitingPermissions.CandidateWrite);

        g.MapPost("/candidates/{id:guid}/merge", (Guid id, MergeCandidateRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new MergeCandidatesCommand(id, body.SourceId), ct))
            .WithName("mergeCandidates").RequireFeature(feature).RequirePermission(RecruitingPermissions.CandidateMerge);

        g.MapPost("/candidates/{id:guid}/files", async (Guid id, IFormFile? file, string? kind, IDispatcher d, CancellationToken ct) =>
            {
                if (file is null || file.Length == 0)
                    throw new AppException("file_missing", "Додайте файл у полі «file».", 400);
                await using var stream = file.OpenReadStream();
                var result = await d.Send(new UploadCandidateFileCommand(id, stream, file.FileName, file.ContentType, kind ?? CandidateFileKind.Resume), ct);
                return TypedResults.Created($"/api/v1/files/{result.FileId}", result);
            })
            .WithName("uploadCandidateFile")
            .WithMetadata(new RequestSizeLimitAttribute(maxUpload), new RequestFormLimitsAttribute { MultipartBodyLengthLimit = maxUpload })
            .DisableAntiforgery()
            .Accepts<IFormFile>("multipart/form-data")
            .RequireFeature(feature).RequirePermission(RecruitingPermissions.CandidateWrite);

        g.MapGet("/vacancies/{id:guid}", (Guid id, IDispatcher d, CancellationToken ct) => d.Query(new GetVacancyQuery(id), ct))
            .WithName("getVacancy").RequireFeature(feature).RequirePermission(RecruitingPermissions.VacancyRead);

        g.MapGet("/vacancies/{id:guid}/board", (Guid id, IDispatcher d, CancellationToken ct) => d.Query(new GetBoardQuery(id), ct))
            .WithName("getVacancyBoard").RequireFeature(feature).RequirePermission(RecruitingPermissions.CandidateRead);

        // Прив'язка до вакансії — окремий запит після createCandidate, і інтерфейс повторює саме його (прототип v4). Природний захист
        // від повтору — унікальний індекс (кандидат, вакансія): 409 application_exists, другого найму й листа немає (ADR-0019, п. 7).
        g.MapPost("/vacancies/{id:guid}/applications", async (Guid id, ApplyRequest body,
                [FromHeader(Name = IdempotencyEndpointExtensions.HeaderName)] string? idempotencyKey, IDispatcher d, CancellationToken ct) =>
            {
                var result = await d.Send(new ApplyCandidateCommand(id, body.CandidateId, body.SendLetter ?? true), ct);
                return TypedResults.Created($"/api/v1/recruiting/applications/{result.Id}", result);
            })
            .WithName("applyCandidate")
            .WithDescription(
                "Додає кандидата на вакансію. Заголовок Idempotency-Key (необов'язковий) робить повтор безпечним: повтор повертає ту саму " +
                "відповідь 201 із заголовком Idempotency-Replayed: true і не створює другого найму. 409 application_exists — кандидат уже на " +
                "цій вакансії; 409 vacancy_closed — вакансію закрито. Коди ключа: idempotency_key_invalid (400), idempotency_key_reused (422), " +
                "idempotency_in_progress (409).")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .RequireFeature(feature).RequirePermission(RecruitingPermissions.CandidateWrite)
            .WithIdempotency(required: false);

        g.MapPost("/vacancies/{id:guid}/applications/by-contact", async (Guid id, ApplyByContactRequest body,
                [FromHeader(Name = IdempotencyEndpointExtensions.HeaderName)] string? idempotencyKey, IDispatcher d, CancellationToken ct) =>
            {
                var result = await d.Send(new ApplyByContactCommand(id, body.Email, body.Phone, body.SendLetter ?? true), ct);
                return TypedResults.Created($"/api/v1/recruiting/applications/{result.Id}", result);
            })
            .WithName("applyCandidateByContact")
            .WithDescription(
                "«Продовжити за контактом»: додає наявного кандидата на вакансію (обов'язкова, у шляху) за точним email чи телефоном, " +
                "навіть якщо його картка недоступна користувачу. Idempotency-Key — як у applyCandidate. 404 candidate_not_found — " +
                "кандидата з такими контактами немає; 409 application_exists — уже на цій вакансії.")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .RequireFeature(feature).RequirePermission(RecruitingPermissions.CandidateWrite)
            .WithIdempotency(required: false);

        g.MapPost("/vacancies/{id:guid}/publications", async (Guid id, PublicationRequest body, IDispatcher d, CancellationToken ct) =>
                TypedResults.Created($"/api/v1/recruiting/vacancies/{id}", await d.Send(new AddPublicationCommand(id, body.Site, body.Url, body.PublishedOn), ct)))
            .WithName("addPublication").RequireFeature(feature).RequirePermission(RecruitingPermissions.PublicationWrite);

        g.MapGet("/vacancies/{id:guid}/publication-text", (Guid id, IDispatcher d, CancellationToken ct) =>
                d.Query(new PublicationTextQuery(id), ct))
            .WithName("getPublicationText").RequireFeature(feature).RequirePermission(RecruitingPermissions.VacancyRead);

        g.MapGet("/applications/{id:guid}", (Guid id, IDispatcher d, CancellationToken ct) => d.Query(new GetHiringCardQuery(id), ct))
            .WithName("getApplication").RequireFeature(feature).RequirePermission(RecruitingPermissions.CandidateRead);

        g.MapPost("/applications/{id:guid}/move", (Guid id, MoveRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new MoveApplicationCommand(id, body.Stage, body.Comment, body.SendLetter ?? true, body.RejectReason, body.Version), ct))
            .WithName("moveApplication")
            .WithDescription(
                "Переводить найм (кандидат × вакансія) на етап; інші найми кандидата не змінюються. version — версія етапу найму з відповіді, карти " +
                "чи дошки (ціле число, росте лише при зміні етапу чи статусу; службові зміни рядка — позначка SLA, short list — її не змінюють): " +
                "застаріла дає 409 application_version_conflict з currentStage, currentStageName, currentStatus, version, changedById і changedAt " +
                "(останній перехід; ім'я інтерфейс бере за id), нічого не змінюється й сервер не повторює спробу. Без version — як раніше " +
                "(повтор до 3 разів). Відповідь: version (нова), number, slaDays, slaDueAt, isOverdue, overdueDays, daysOnStage (календарні доби за " +
                "Києвом; SLA-поля лише для активного найму, для закритого — null), transitionId і letter {requested, status}: queued — лист " +
                "поставлено в чергу (не «надіслано»), toggle_off, no_template, no_email, not_requested. Перехід на offer чи hired заявки, що проходила " +
                "psych_check і має передану картку психолога: без recruiting.psych-conclusion.read в області заявки — 403 " +
                "psych_conclusion_permission_required (однаково для будь-якого висновку); висновок conditional без прийнятої відповідальності за поточну " +
                "редакцію хоч однієї картки — 422 psych_responsibility_required; Psychology недоступна — 503 psych_status_unavailable.")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireFeature(feature).RequirePermission(RecruitingPermissions.ApplicationMove);

        g.MapPost("/applications/{id:guid}/psych-conclusion/accept-responsibility",
                (Guid id, AcceptPsychConclusionResponsibilityRequest body, IDispatcher d, CancellationToken ct) =>
                    d.Send(new AcceptPsychConclusionResponsibilityCommand(id, body.AssessmentId, body.Revision), ct))
            .WithName("acceptPsychConclusionResponsibility")
            .WithSummary("Прийняти відповідальність за висновок психолога «умовно рекомендовано» (за поточною редакцією картки).")
            .WithDescription(
                "Потрібні recruiting.decision.write і recruiting.psych-conclusion.read, заявка — в області обох (інакше 404 application_not_found). " +
                "assessmentId — id переданої картки з psychConclusion.items карти найму, revision — її поточна редакція. Відповідь — psychConclusion " +
                "(state, items). Картки немає, вона чернетка, ручна чи іншої заявки — 404 not_found; висновок не conditional — 422 " +
                "psych_conclusion_not_conditional; редакція не поточна (психолог змінив висновок) — 409 psych_conclusion_changed з currentRevision; " +
                "Psychology недоступна — 503 psych_status_unavailable. Повтор з тією самою парою повертає 200 і нічого не змінює (без Idempotency-Key). " +
                "Прийняття не є рішенням approve: його керівник ухвалює окремо.")
            .Produces<PsychConclusionDto>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireFeature(feature).RequirePermission(RecruitingPermissions.DecisionWrite).RequirePermission(RecruitingPermissions.PsychConclusionRead);

        g.MapGet("/applications/{id:guid}/letter-preview", (Guid id, string stage, IDispatcher d, CancellationToken ct) =>
                d.Query(new LetterPreviewQuery(id, stage), ct))
            .WithName("previewLetter").RequireFeature(RecruitingModule.LettersFeature.Key).RequirePermission(RecruitingPermissions.ApplicationMove);

        g.MapPost("/applications/{id:guid}/scorecards", async (Guid id, ScorecardRequest body, IDispatcher d, CancellationToken ct) =>
                TypedResults.Created($"/api/v1/recruiting/applications/{id}",
                    await d.Send(new AddScorecardCommand(id, body.Stage, body.Scores, body.Recommendation, body.Comment), ct)))
            .WithName("addScorecard").RequireFeature(feature).RequirePermission(RecruitingPermissions.ScorecardWrite);

        g.MapPost("/applications/{id:guid}/comments", async (Guid id, CommentRequest body, IDispatcher d, CancellationToken ct) =>
                TypedResults.Created($"/api/v1/recruiting/applications/{id}", await d.Send(new AddCommentCommand(id, body.Text), ct)))
            .WithName("addApplicationComment").RequireFeature(feature).RequirePermission(RecruitingPermissions.ScorecardWrite);

        g.MapPost("/applications/{id:guid}/decision", async (Guid id, ApplicationDecisionRequest body, IDispatcher d, CancellationToken ct) =>
                TypedResults.Created($"/api/v1/recruiting/applications/{id}", await d.Send(new DecideCommand(id, body.Decision, body.Comment), ct)))
            .WithName("decideApplication").RequireFeature(feature).RequirePermission(RecruitingPermissions.DecisionWrite);

        g.MapPost("/applications/{id:guid}/security-check", async (Guid id, SecurityCheckRequest body, IDispatcher d, CancellationToken ct) =>
                TypedResults.Created($"/api/v1/recruiting/applications/{id}/security-check",
                    await d.Send(new RecordSecurityCheckCommand(id, body.Conclusion, body.Comment), ct)))
            .WithName("recordSecurityCheck").RequireFeature(feature).RequirePermission(RecruitingPermissions.SecurityCheckWrite);

        g.MapGet("/applications/{id:guid}/security-check", (Guid id, IDispatcher d, CancellationToken ct) =>
                d.Query(new ListSecurityChecksQuery(id), ct))
            .WithName("listSecurityChecks").RequireFeature(feature).RequirePermission(RecruitingPermissions.SecurityCheckWrite);

        MapOffer(g);
    }

    /// <summary>Офер за заявкою кандидата (TDD offer-approval): перегляд, чернетка, скасування, погодження, правила підрозділу.</summary>
    private static void MapOffer(RouteGroupBuilder g)
    {
        var offer = RecruitingModule.OfferFeature.Key;
        var candidates = RecruitingModule.CandidatesFeature.Key;
        g.MapGet("/applications/{id:guid}/offer", (Guid id, IDispatcher d, CancellationToken ct) => d.Query(new GetOfferQuery(id), ct))
            .WithName("getOffer").RequireFeature(candidates).RequireFeature(offer).RequirePermission(RecruitingPermissions.OfferRead);
        g.MapPut("/applications/{id:guid}/offer", (Guid id, OfferRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new SaveOfferCommand(id, body.PositionName, body.StartDate, body.SalaryAmount, body.SalaryCurrency,
                    body.ProbationMonths, body.Conditions, body.RespondBy, body.RowVersion, body.ClearSalary ?? false), ct))
            .WithName("saveOffer")
            .WithDescription("Зберігає чернетку оферу. salaryAmount = null або поле відсутнє — оклад не змінюється; очистити оклад — лише clearSalary = true. Сума чи clearSalary без org.salary.read на підрозділ вакансії — 403 salary_forbidden.").RequireFeature(candidates).RequireFeature(offer).RequirePermission(RecruitingPermissions.OfferWrite);
        g.MapPut("/applications/{id:guid}/offer/salary", (Guid id, OfferSalaryRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new SetOfferSalaryCommand(id, body.SalaryAmount, body.RowVersion), ct))
            .WithName("setOfferSalary")
            .WithDescription("C&B вносить у чернетку оферу лише оклад (Q-340); інших умов тут немає. Потрібні recruiting.offer.salary й org.salary.read на підрозділ вакансії. " +
                             "404 offer_not_found — рекрутер ще не створив чернетки; 409 offer_not_draft — офер уже на погодженні чи закритий.")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireFeature(candidates).RequireFeature(offer).RequirePermission(RecruitingPermissions.OfferRead).RequirePermission(RecruitingPermissions.OfferSalary);
        g.MapPost("/applications/{id:guid}/offer/cancel", (Guid id, IDispatcher d, CancellationToken ct) =>
                d.Send(new CancelOfferCommand(id), ct))
            .WithName("cancelOffer").RequireFeature(candidates).RequireFeature(offer).RequirePermission(RecruitingPermissions.OfferWrite);
        g.MapPost("/applications/{id:guid}/offer/submit", (Guid id, SubmitOfferRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new SubmitOfferCommand(id, body.RowVersion), ct))
            .WithName("submitOffer")
            .WithDescription("Подає чернетку на погодження керівнику вакансії, C&B і, за правилом підрозділу, HRBP (паралельно). 409 offer_stage_required — заявка не на етапі «Офер»; 422 offer_incomplete — не всі умови; 409 offer_no_approver — крок нікому вирішити (step).")
            .RequireFeature(candidates).RequireFeature(offer).RequirePermission(RecruitingPermissions.OfferWrite);
        // Право на крок залежить від його виду, тож тут — лише читання оферу; решту перевіряє DecideOfferHandler.
        g.MapPost("/applications/{id:guid}/offer/decision", (Guid id, OfferDecisionRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new DecideOfferCommand(id, body.StepId, body.Approve, body.Comment), ct))
            .WithName("decideOffer")
            .WithDescription("Рішення за кроком погодження: погодити або повернути з коментарем (повернення закриває решту кроків). 403 — крок не ваш; 409 self_approval — ви подали цей офер; 409 offer_salary_author — ви вносили оклад, а в підрозділі є інший C&B; 409 offer_step_closed — крок уже закрито.")
            .RequireFeature(candidates).RequireFeature(offer).RequirePermission(RecruitingPermissions.OfferRead);
        g.MapGet("/applications/{id:guid}/offer/letter", (Guid id, IDispatcher d, CancellationToken ct) => d.Query(new OfferLetterPreviewQuery(id), ct))
            .WithName("previewOfferLetter")
            .WithDescription("Лист кандидату з умовами чинної версії. Без org.salary.read замість суми — «прихований»; у самому листі суму підставляє сервер (Q-302).")
            .RequireFeature(candidates).RequireFeature(offer).RequirePermission(RecruitingPermissions.OfferWrite);
        g.MapPost("/applications/{id:guid}/offer/send", (Guid id, SendOfferRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new SendOfferCommand(id, body.SendLetter, body.RowVersion), ct))
            .WithName("sendOffer")
            .WithDescription("Надсилає погоджений офер кандидату (sendLetter = false — умови передано особисто). Уже надісланий можна надіслати листом ще раз. 409 offer_not_approved, candidate_no_email, letters_disabled; 422 offer_respond_by_passed.")
            .RequireFeature(candidates).RequireFeature(offer).RequirePermission(RecruitingPermissions.OfferWrite);
        g.MapPost("/applications/{id:guid}/offer/response", (Guid id, OfferResponseRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new RespondOfferCommand(id, body.Accepted, body.Reason, body.ReasonKind, body.RowVersion), ct))
            .WithName("respondOffer")
            .WithDescription("Відповідь кандидата, яку вносить рекрутер; відмова — з причиною й, для звіту «Офери», її видом (reasonKind: salary, other_offer, counter_offer, conditions, location, other). Можна й після спливу строку; внесену відповідь можна змінити на протилежну, доки заявка відкрита. 409 offer_not_sent.")
            .RequireFeature(candidates).RequireFeature(offer).RequirePermission(RecruitingPermissions.OfferWrite);
        g.MapGet("/vacancies/{id:guid}/offer-rules", (Guid id, IDispatcher d, CancellationToken ct) => d.Query(new GetOfferRulesQuery(id), ct))
            .WithName("getOfferRules").RequireFeature(candidates).RequireFeature(offer).RequirePermission(RecruitingPermissions.OfferRead);
        g.MapPut("/vacancies/{id:guid}/offer-rules", (Guid id, OfferRulesRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new SetOfferRulesCommand(id, body.HrbpApproval, body.OfferRequired), ct))
            .WithName("setOfferRules")
            .WithDescription("Чи погоджує офери HRBP у підрозділі вакансії (діє й на нижчі підрозділи без власного правила; лише на наступні подання) і чи потрібен прийнятий офер для етапу «Прийнятий» (лише ця вакансія). Поле без значення не змінюється.")
            .RequireFeature(candidates).RequireFeature(offer).RequirePermission(RecruitingPermissions.RequisitionApprove);
    }

    /// <summary>
    /// AI в рекрутингу (зріз 3) і ручні екрани-заглушки (ADR-0011): профіль, short list, набір питань. AI-ендпоінти — 404, поки
    /// вимкнено ai.tasks чи тогл типу; ручні працюють за тоглом кандидатів.
    /// </summary>
    private static void MapAi(RouteGroupBuilder g)
    {
        var feature = RecruitingModule.CandidatesFeature.Key;
        var tasks = AiFeatureKeys.Tasks;

        g.MapPost("/candidates/{id:guid}/ai/resume-parse", async (Guid id, ResumeParseRequest body, IDispatcher d, CancellationToken ct) =>
                TypedResults.Accepted((string?)null, await d.Send(new StartResumeParseCommand(id, body.FileId), ct)))
            .WithName("startResumeParse").RequireFeature(feature).RequireFeature(tasks).RequireFeature(RecruitingModule.AiResumeParseFeature.Key)
            .RequirePermission(RecruitingPermissions.AiRequest);

        g.MapGet("/candidates/{id:guid}/ai/resume-parse/{taskId:guid}", (Guid id, Guid taskId, IDispatcher d, CancellationToken ct) =>
                d.Query(new GetResumeParseQuery(id, taskId), ct))
            .WithName("getResumeParse").RequireFeature(feature).RequireFeature(tasks).RequireFeature(RecruitingModule.AiResumeParseFeature.Key)
            .RequirePermission(RecruitingPermissions.CandidateRead);

        g.MapPost("/candidates/{id:guid}/ai/resume-parse/{taskId:guid}/apply", (Guid id, Guid taskId, ApplyResumeParseRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new ApplyResumeParseCommand(id, taskId, body.Fields ?? [], body.Profile ?? []), ct))
            .WithName("applyResumeParse").RequireFeature(feature).RequireFeature(tasks).RequireFeature(RecruitingModule.AiResumeParseFeature.Key)
            .RequirePermission(RecruitingPermissions.CandidateWrite);

        g.MapGet("/candidates/{id:guid}/profile", (Guid id, IDispatcher d, CancellationToken ct) => d.Query(new GetProfileQuery(id), ct))
            .WithName("getCandidateProfile").RequireFeature(feature).RequirePermission(RecruitingPermissions.CandidateRead);

        g.MapPut("/candidates/{id:guid}/profile", (Guid id, ProfileRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new PutProfileCommand(id, body.Summary, body.TotalExperienceYears, body.Skills, body.Languages, body.Experience, body.Education), ct))
            .WithName("putCandidateProfile").RequireFeature(feature).RequirePermission(RecruitingPermissions.CandidateWrite);

        g.MapPost("/vacancies/{id:guid}/ai/shortlist", async (Guid id, StartShortlistRequest? body, IDispatcher d, CancellationToken ct) =>
                TypedResults.Accepted((string?)null, await d.Send(new StartShortlistCommand(id, body?.Stages), ct)))
            .WithName("startShortlist").RequireFeature(feature).RequireFeature(tasks).RequireFeature(RecruitingModule.AiShortlistFeature.Key)
            .RequirePermission(RecruitingPermissions.AiRequest);

        g.MapGet("/vacancies/{id:guid}/ai/shortlist", (Guid id, IDispatcher d, CancellationToken ct) => d.Query(new GetShortlistQuery(id), ct))
            .WithName("getShortlist").RequireFeature(feature).RequireFeature(tasks).RequireFeature(RecruitingModule.AiShortlistFeature.Key)
            .RequirePermission(RecruitingPermissions.CandidateRead);

        g.MapPost("/vacancies/{id:guid}/ai/shortlist/{taskId:guid}/decisions", (Guid id, Guid taskId, ShortlistDecisionsRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new DecideShortlistCommand(id, taskId, body.Items ?? []), ct))
            .WithName("decideShortlist").RequireFeature(feature).RequireFeature(tasks).RequireFeature(RecruitingModule.AiShortlistFeature.Key)
            .RequirePermission(RecruitingPermissions.ShortlistWrite);

        g.MapPost("/applications/{id:guid}/shortlist", (Guid id, ShortlistRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new SetShortlistCommand(id, body.Shortlisted), ct))
            .WithName("setApplicationShortlist").RequireFeature(feature).RequirePermission(RecruitingPermissions.ShortlistWrite);

        g.MapPost("/vacancies/{id:guid}/ai/interview-questions", async (Guid id, StartQuestionsRequest? body, IDispatcher d, CancellationToken ct) =>
                TypedResults.Accepted((string?)null, await d.Send(new StartInterviewQuestionsCommand(id, body?.ApplicationId), ct)))
            .WithName("startInterviewQuestions").RequireFeature(feature).RequireFeature(tasks).RequireFeature(RecruitingModule.AiInterviewQuestionsFeature.Key)
            .RequirePermission(RecruitingPermissions.AiRequest);

        g.MapGet("/vacancies/{id:guid}/interview-questions", (Guid id, Guid? applicationId, IDispatcher d, CancellationToken ct) =>
                d.Query(new GetInterviewQuestionsQuery(id, applicationId), ct))
            .WithName("getInterviewQuestions").RequireFeature(feature).RequirePermission(RecruitingPermissions.CandidateRead);

        g.MapPut("/vacancies/{id:guid}/interview-questions", (Guid id, Guid? applicationId, QuestionSetRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new PutInterviewQuestionsCommand(id, applicationId, body.Questions ?? [], body.Criteria ?? [], body.AiTaskId, body.Decisions), ct))
            .WithName("putInterviewQuestions").RequireFeature(feature).RequirePermission(RecruitingPermissions.InterviewQuestionsWrite);
    }
}
