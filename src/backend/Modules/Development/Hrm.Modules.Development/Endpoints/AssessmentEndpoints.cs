using Hrm.Modules.Development.Application;
using Hrm.Modules.Development.Contracts;
using Hrm.Platform.Features;
using Hrm.Platform.Security;

namespace Hrm.Modules.Development.Endpoints;

/// <summary>
/// Зріз 4 (тогл <c>development.assessment</c>): моделі компетенцій, оціночні сесії, анкети оцінювачів, результати (ADR-0029). Картки й результати — з журналом
/// доступу до відповіді (збій — 503 access_log_unavailable). Відповідь оцінювача не має <c>Idempotency-Key</c>: сховище ключів зв'язало б людину з анкетою, а
/// повтор зупиняє 409 <c>assessment_answered</c>.
/// </summary>
internal static class AssessmentEndpoints
{
    public static void MapAssessments(this RouteGroupBuilder development)
    {
        const string Manage = DevelopmentPermissionCodes.AssessmentManage;
        const string Hidden = " Чужа область, власне оцінювання й відсутнє — однаковий 404.";
        const string Locked = " version обов'язкова (422 version_required), застаріла — 409 concurrency.";
        var g = development.MapGroup("/assessments").RequireFeature(DevelopmentFeatureKeys.Assessment);

        // ---- Моделі компетенцій ----
        g.MapGet("/models", (AssessmentModels s, CancellationToken ct) => s.List(ct))
            .WithName("listCompetencyModels").RequirePermission(Manage);
        g.MapGet("/models/{id:guid}", (Guid id, AssessmentModels s, CancellationToken ct) => s.Get(id, ct))
            .WithName("getCompetencyModel").WithDescription("Коди: model_not_found (404).").RequirePermission(Manage);
        g.MapPost("/models", (CompetencyModelBody body, AssessmentModels s, CancellationToken ct) => s.Create(body, ct))
            .WithName("createCompetencyModel").WithDescription("Чернетка моделі; лише область «все» (403). Коди: title_invalid, model_invalid (422).").RequirePermission(Manage);
        g.MapPut("/models/{id:guid}", (Guid id, CompetencyModelBody body, AssessmentModels s, CancellationToken ct) => s.Update(id, body, ct))
            .WithName("updateCompetencyModel").WithDescription("Уся модель одним PUT, лише чернетка. Коди: model_not_found (404), title_invalid, model_invalid (422), model_locked (409)." + Locked)
            .RequirePermission(Manage);
        g.MapPost("/models/{id:guid}/activate", (Guid id, LearningVersionBody? body, AssessmentModels s, CancellationToken ct) => s.Activate(id, body, ct))
            .WithName("activateCompetencyModel").WithDescription("Чернетка → чинна. Коди: model_not_found (404), model_status_invalid (409)." + Locked).RequirePermission(Manage);
        g.MapPost("/models/{id:guid}/archive", (Guid id, LearningVersionBody? body, AssessmentModels s, CancellationToken ct) => s.Archive(id, body, ct))
            .WithName("archiveCompetencyModel").WithDescription("Нові сесії модель не обирають, наявні її зберігають. Коди: model_not_found (404), model_status_invalid (409)." + Locked)
            .RequirePermission(Manage);
        g.MapPost("/models/{id:guid}/copy", (Guid id, AssessmentModels s, CancellationToken ct) => s.Copy(id, ct))
            .WithName("copyCompetencyModel").WithDescription("Нова чернетка з тим самим змістом. Коди: model_not_found (404).").RequirePermission(Manage);

        // ---- Сесії ----
        g.MapGet("/sessions", (string? status, string? cursor, AssessmentSessions s, CancellationToken ct) => s.List(status, cursor, ct))
            .WithName("listAssessmentSessions").WithDescription("Власні сесії й ті, де є працівники області. Коди: validation (422).").RequirePermission(Manage);
        g.MapGet("/sessions/{id:guid}", (Guid id, AssessmentSessions s, CancellationToken ct) => s.Get(id, ct))
            .WithName("getAssessmentSession").WithDescription("Лише оцінювані області, без самого користувача. Коди: assessment_session_not_found (404).").RequirePermission(Manage);
        g.MapPost("/sessions", (AssessmentSessionBody body, AssessmentSessions s, CancellationToken ct) => s.Create(body, ct))
            .WithName("createAssessmentSession").WithDescription("Коди: title_invalid, assessment_roles_invalid, assessment_dates_invalid, model_not_active (422).").RequirePermission(Manage);
        g.MapPut("/sessions/{id:guid}", (Guid id, AssessmentSessionBody body, AssessmentSessions s, CancellationToken ct) => s.Update(id, body, ct))
            .WithName("updateAssessmentSession")
            .WithDescription("Автор або область «все» (інакше 403). Після запуску — лише назва й дата. Коди: assessment_session_not_found (404); title_invalid, assessment_roles_invalid, " +
                             "assessment_dates_invalid, model_not_active (422); assessment_locked, assessment_status_invalid (409)." + Locked)
            .RequirePermission(Manage);
        g.MapGet("/departments", (AssessmentSessions s, CancellationToken ct) => s.Departments(ct))
            .WithName("listAssessmentDepartments").WithDescription("Підрозділи області для вибору людей.").RequirePermission(Manage);
        g.MapGet("/people", (Guid? departmentId, string? q, AssessmentSessions s, CancellationToken ct) => s.People(departmentId, q, ct))
            .WithName("listAssessmentPeople")
            .WithDescription("Працівники області без самого користувача, до 100: підрозділ з підлеглими або пошук від 3 літер. Коди: validation (422), department_not_found (404).")
            .RequirePermission(Manage);
        g.MapPost("/sessions/{id:guid}/subjects", (Guid id, AssessmentSubjectsBody body, AssessmentSessions s, CancellationToken ct) => s.AddSubjects(id, body, ct))
            .WithName("addAssessmentSubjects")
            .WithDescription("Працівники області (не сам користувач); самооцінка й керівник додаються одразу. Коди: assessment_session_not_found, person_not_found (404); validation, " +
                             "assessment_too_many (422); assessment_status_invalid (409).")
            .RequirePermission(Manage);
        g.MapPost("/sessions/{id:guid}/activate", (Guid id, LearningVersionBody? body, AssessmentSessions s, CancellationToken ct) => s.Activate(id, body, ct))
            .WithName("activateAssessmentSession")
            .WithDescription("Запуск збору й запрошення оцінювачам. Коди: assessment_empty, assessment_raters_missing (з subjects), assessment_dates_invalid (422); assessment_status_invalid (409)." + Locked)
            .RequirePermission(Manage);
        g.MapPost("/sessions/{id:guid}/close", (Guid id, LearningVersionBody? body, AssessmentSessions s, CancellationToken ct) => s.Close(id, body, ct))
            .WithName("closeAssessmentSession").WithDescription("Завершення збору й підрахунок результатів. Коди: assessment_status_invalid (409)." + Locked).RequirePermission(Manage);
        g.MapPost("/sessions/{id:guid}/cancel", (Guid id, LearningVersionBody? body, AssessmentSessions s, CancellationToken ct) => s.Cancel(id, body, ct))
            .WithName("cancelAssessmentSession").WithDescription("Скасування: зібрані відповіді видаляються. Коди: assessment_status_invalid (409)." + Locked).RequirePermission(Manage);

        // ---- Оцінюваний ----
        g.MapGet("/subjects/{id:guid}", (Guid id, AssessmentSessions s, CancellationToken ct) => s.Card(id, ct))
            .WithName("getAssessmentSubject")
            .WithDescription("Оцінювачі, хто відповів; після завершення — результат, коментарі, висновок. Коди: assessment_not_found (404), access_log_unavailable (503)." + Hidden)
            .RequirePermission(Manage);
        g.MapGet("/subjects/{id:guid}/rater-options", (Guid id, string? q, AssessmentSessions s, CancellationToken ct) => s.RaterOptions(id, q, ct))
            .WithName("listAssessmentRaterOptions")
            .WithDescription("Без q — керівник, підлеглі й колеги підрозділу з підказаною роллю; з q — пошук працівників області. Коди: assessment_not_found (404)." + Hidden)
            .RequirePermission(Manage);
        g.MapPut("/subjects/{id:guid}/raters", (Guid id, AssessmentRatersBody body, AssessmentSessions s, CancellationToken ct) => s.SetRaters(id, body, ct))
            .WithName("setAssessmentRaters")
            .WithDescription("Увесь перелік. Коди: assessment_not_found, person_not_found (404); assessment_raters_invalid (422); assessment_rater_locked (уже відповів чи відмовився), " +
                             "assessment_status_invalid (409)." + Locked + Hidden)
            .RequirePermission(Manage);
        g.MapPost("/subjects/{id:guid}/remove", (Guid id, LearningVersionBody? body, AssessmentSessions s, CancellationToken ct) => s.RemoveSubject(id, body, ct))
            .WithName("removeAssessmentSubject").WithDescription("Прибрати людину до завершення сесії разом із зібраними відповідями. Коди: assessment_not_found (404), assessment_status_invalid (409)." + Locked)
            .RequirePermission(Manage);
        g.MapPut("/subjects/{id:guid}/conclusion", (Guid id, AssessmentConclusionBody body, AssessmentSessions s, CancellationToken ct) => s.SetConclusion(id, body, ct))
            .WithName("setAssessmentConclusion")
            .WithDescription("Висновок HR (шифр) після завершення. Коди: assessment_not_found (404), conclusion_invalid (422), assessment_status_invalid, assessment_released (409)." + Locked + Hidden)
            .RequirePermission(Manage);
        g.MapPost("/subjects/{id:guid}/release", (Guid id, LearningVersionBody? body, AssessmentSessions s, CancellationToken ct) => s.Release(id, body, ct))
            .WithName("releaseAssessmentResult")
            .WithDescription("Відкрити результат працівнику з повідомленням. Коди: assessment_not_found (404), conclusion_required (422), assessment_status_invalid, assessment_released (409)." + Locked + Hidden)
            .RequirePermission(Manage);

        // ---- Керівник ----
        g.MapGet("/team", (Guid? departmentId, string? cursor, AssessmentTeam s, CancellationToken ct) => s.List(departmentId, cursor, ct))
            .WithName("listTeamAssessments")
            .WithDescription("Результати завершених сесій працівників області без себе; без зв'язку з особою — порожньо. Коди: department_not_found (404), access_log_unavailable (503).")
            .RequirePermission(DevelopmentPermissionCodes.AssessmentRead);
        g.MapGet("/team/{id:guid}", (Guid id, AssessmentTeam s, CancellationToken ct) => s.Get(id, ct))
            .WithName("getTeamAssessment")
            .WithDescription("Оцінки за групами й висновок, без коментарів і переліку оцінювачів. Коди: assessment_not_found (404), access_log_unavailable (503)." + Hidden)
            .RequirePermission(DevelopmentPermissionCodes.AssessmentRead);

        // Свої анкети й результат: лише вхід (access.me.read є в кожної ролі) і зв'язок з особою, як /me/idp.
        const string OwnData = "access.me.read";
        var me = development.MapGroup("/me/assessments").RequireFeature(DevelopmentFeatureKeys.Assessment);
        me.MapGet("/", (AssessmentAnswers s, CancellationToken ct) => s.Mine(ct))
            .WithName("getMyAssessments").WithDescription("Анкети активних сесій і відкриті мені результати. Без зв'язку з особою — linked = false.").RequirePermission(OwnData);
        me.MapGet("/tasks/{taskId:guid}", (Guid taskId, AssessmentAnswers s, CancellationToken ct) => s.Form(taskId, ct))
            .WithName("getMyAssessmentForm").WithDescription("Коди: assessment_not_found (404), assessment_closed (409).").RequirePermission(OwnData);
        me.MapPost("/answers", async (AssessmentAnswerBody body, AssessmentAnswers s, CancellationToken ct) =>
            {
                await s.Submit(body, ct);
                return Results.NoContent();
            })
            .WithName("submitMyAssessment")
            .WithDescription("Одна відповідь на анкету, змінити її не можна. Коди: assessment_not_found (404); assessment_scores_incomplete, assessment_score_invalid, assessment_comment_invalid (422); " +
                             "assessment_answered, assessment_closed, concurrency (409); assessment_not_saved (503, можна повторити).")
            .Produces(StatusCodes.Status204NoContent).RequirePermission(OwnData);
        me.MapPost("/decline", async (AssessmentTaskBody body, AssessmentAnswers s, CancellationToken ct) =>
            {
                await s.Decline(body.TaskId, ct);
                return Results.NoContent();
            })
            .WithName("declineMyAssessment")
            .WithDescription("Відмова: «не працюю з цією людиною». Коди: assessment_not_found (404), assessment_self_decline (422), assessment_answered, assessment_closed (409).")
            .Produces(StatusCodes.Status204NoContent).RequirePermission(OwnData);
        me.MapGet("/results/{id:guid}", (Guid id, AssessmentAnswers s, CancellationToken ct) => s.MyResult(id, ct))
            .WithName("getMyAssessmentResult").WithDescription("Лише відкритий HR результат. Коди: assessment_not_found (404).").RequirePermission(OwnData);
    }
}
