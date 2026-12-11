using Hrm.Modules.Veterans.Application;
using Hrm.Modules.Veterans.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Idempotency;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Hrm.Modules.Veterans.Endpoints;

internal static class VeteransEndpoints
{
    private const string Created = "Повторний POST із тим самим Idempotency-Key повертає ту саму відповідь 201 із заголовком Idempotency-Replayed: true і нічого не створює. ";

    public static void Map(IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/veterans").WithTags("Veterans").RequireFeature(VeteransFeatureKeys.Module);
        g.AddEndpointFilter(async (ctx, next) =>
        {
            ctx.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(ctx);
        });

        g.MapGet("/reference", () => VeteranCaseService.Reference())
            .WithName("getVeteranReference")
            .WithDescription("Довідники супроводу: категорії, етапи, теми запитів, статуси, підсумки, причини закриття, канали контакту (коди й назви).")
            .RequirePermission(VeteransPermissionCodes.CaseRead);

        g.MapPost("/people/search", (VeteranPeopleSearchRequest body, VeteranCaseService s, CancellationToken ct) => s.SearchPeople(body, ct))
            .WithName("searchVeteranPeople")
            .WithDescription("Пошук особи для нової картки за ПІБ (від 3 символів, до 20 осіб). Потребує й veterans.case.reveal (інакше 403): область — перетин case.write і case.reveal. " +
                             "hasActiveCase = true лише для картки, яку користувач бачить з case.reveal (або веде). Рядок журналу доступу (veteran_person_search, list: id осіб і кількість, " +
                             "без рядка пошуку) зберігається до відповіді: збій журналу — 503 access_log_unavailable без імен. Рядок пошуку ходить лише в тілі POST. 422 validation — короткий запит.")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireSupport().RequirePermission(VeteransPermissionCodes.CaseWrite);

        g.MapGet("/cases", (string? view, string? stage, string? category, Guid? coordinatorId, string? q, string? cursor, int? limit, VeteranCaseService s, CancellationToken ct) =>
                s.List(view, stage, category, coordinatorId, q, cursor, limit, ct))
            .WithName("listVeteranCases")
            .WithDescription("Список карток області за кодами (ПІБ немає). view: mine (за замовчуванням), attention, closed, all. q шукає лише за кодом (17, В-017). " +
                             "Сортування: найближчий строк наступної дії, потім код. Рядок журналу доступу (list) зберігається до розшифрування: збій журналу — 503 access_log_unavailable без даних.")
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireSupport().RequirePermission(VeteransPermissionCodes.CaseRead);

        g.MapPost("/cases", async (VeteranCaseCreateRequest body, [FromHeader(Name = IdempotencyEndpointExtensions.HeaderName)] string? idempotencyKey, VeteranCaseService s, CancellationToken ct) =>
            {
                var card = await s.Create(body, ct);
                return TypedResults.Created($"/api/v1/veterans/cases/{card.Id}", card);
            })
            .WithName("createVeteranCase")
            .WithDescription(Created + "Дата згоди обов'язкова. Коди: veteran_person_not_found (404, особа поза областю чи відсутня), veteran_case_exists (409; existingCaseId — лише " +
                             "тому, хто бачить ту картку з case.reveal або веде її), veteran_coordinator_invalid (422), validation (422), access_log_unavailable (503: рядок view нової картки " +
                             "пишеться до створення).")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireSupport().RequirePermission(VeteransPermissionCodes.CaseWrite)
            .WithIdempotency(required: false);

        g.MapGet("/cases/{id:guid}", (Guid id, VeteranCaseService s, CancellationToken ct) => s.Get(id, ct))
            .WithName("getVeteranCase")
            .WithDescription("Картка за кодом з запитами й наступними діями (ПІБ немає). Чужа й неіснуюча — однаковий 404 veteran_case_not_found. " +
                             "Рядок журналу доступу (view) зберігається до розшифрування: збій журналу — 503 access_log_unavailable без даних.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireSupport().RequirePermission(VeteransPermissionCodes.CaseRead);

        g.MapPut("/cases/{id:guid}", (Guid id, VeteranCaseUpdateRequest body, VeteranCaseService s, CancellationToken ct) => s.Update(id, body, ct))
            .WithName("updateVeteranCase")
            .WithDescription("Зміна картки з версією, часткове тіло: відсутнє чи null поле — без змін. Дату зустрічі стирає лише clearMeeting: true (разом з nextMeetingOn — 422); " +
                             "deliveryEmail: null — не змінювати, порожній рядок — стерти; закриття — окремою дією. " +
                             "Коди: veteran_case_not_found (404), veteran_case_version_conflict (409, version і changedAt), veteran_case_closed (409), validation (422), access_log_unavailable (503).")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .RequireSupport().RequirePermission(VeteransPermissionCodes.CaseWrite);

        g.MapPost("/cases/{id:guid}/person/read", (Guid id, VeteranCaseService s, CancellationToken ct) => s.ReadPerson(id, ct))
            .WithName("readVeteranCasePerson")
            .WithDescription("Ім'я, підрозділ, посада й контакти особи картки окремою дією. Рядок журналу доступу (view_person) зберігається до читання імені: " +
                             "збій журналу — 503 access_log_unavailable без імені. Ім'я не кешувати й не показувати в списку.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireSupport().RequirePermission(VeteransPermissionCodes.CaseReveal);

        g.MapPost("/cases/{id:guid}/handover", (Guid id, VeteranCaseHandOverRequest body, VeteranCaseService s, CancellationToken ct) => s.HandOver(id, body, ct))
            .WithName("handOverVeteranCase")
            .WithDescription("Передача супроводу координатору з явним одержувачем. Свою картку передає координатор (veterans.case.write) і тоді, коли вона вже поза його областю; " +
                             "чужу — лише veterans.case.assign (403). " +
                             "Одержувач має veterans.case.write в області картки (інакше 422 veteran_coordinator_invalid). Наступні дії попереднього координатора переходять до нового.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .RequireSupport().RequirePermission(VeteransPermissionCodes.CaseWrite);

        g.MapPost("/cases/{id:guid}/close", (Guid id, VeteranCaseCloseRequest body, VeteranCaseService s, CancellationToken ct) => s.Close(id, body, ct))
            .WithName("closeVeteranCase")
            .WithDescription("Закриття картки з причиною (goals_met, declined, left_company, other). Коди: veteran_case_open_requests (409), veteran_case_closed (409), " +
                             "veteran_case_version_conflict (409).")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .RequireSupport().RequirePermission(VeteransPermissionCodes.CaseWrite);

        g.MapPost("/cases/{id:guid}/reopen", (Guid id, VeteranCaseVersionRequest body, VeteranCaseService s, CancellationToken ct) => s.Reopen(id, body, ct))
            .WithName("reopenVeteranCase")
            .WithDescription("Повторне відкриття закритої картки (до стирання за ретенцією). veteran_case_exists (409) — на особу вже є активна картка; " +
                             "veteran_case_not_closed (409).")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireSupport().RequirePermission(VeteransPermissionCodes.CaseWrite);

        g.MapGet("/cases/{id:guid}/history", (Guid id, string? cursor, VeteranCaseService s, CancellationToken ct) => s.History(id, cursor, ct))
            .WithName("listVeteranCaseHistory")
            .WithDescription("Незмінна історія справи (від нових до старих, сторінки по 50). Рядок журналу доступу (view_history) зберігається до розшифрування: " +
                             "збій журналу — 503 access_log_unavailable.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireSupport().RequirePermission(VeteransPermissionCodes.CaseRead);

        g.MapPost("/cases/{id:guid}/notes", async (Guid id, VeteranCaseNoteRequest body, [FromHeader(Name = IdempotencyEndpointExtensions.HeaderName)] string? idempotencyKey,
                VeteranCaseService s, CancellationToken ct) =>
            {
                var (e, created) = await s.AddNote(id, body, idempotencyKey, ct);
                return created ? (IResult)TypedResults.Created($"/api/v1/veterans/cases/{id}/history", e) : TypedResults.Ok(e);
            })
            .WithName("addVeteranCaseNote")
            .WithDescription(Created + "Нотатка до справи (до 2000 символів), за потреби з прив'язкою до запиту (requestId). veteran_case_closed (409) — картку закрито.")
            .Produces<VeteranCaseEventDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireSupport().RequirePermission(VeteransPermissionCodes.CaseWrite)
            .LogCaseBeforeReplay()
            .WithIdempotency(required: false);

        g.MapGet("/coordinators", (Guid? caseId, VeteranCaseService s, CancellationToken ct) => s.Coordinators(caseId, ct))
            .WithName("listVeteranCoordinators")
            .WithDescription("Координатори, яких можна призначити чи кому можна передати картку (veterans.case.write в області картки) з кількістю активних карток " +
                             "в області поточного користувача. " +
                             "Без caseId — користувачі з областю «все» й ті, чия область охоплює область поточного користувача.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireSupport().RequirePermission(VeteransPermissionCodes.CaseWrite);

        g.MapPost("/cases/{id:guid}/requests", async (Guid id, VeteranRequestCreateRequest body, [FromHeader(Name = IdempotencyEndpointExtensions.HeaderName)] string? idempotencyKey,
                VeteranRequestService s, CancellationToken ct) =>
            {
                var (r, created) = await s.Create(id, body, idempotencyKey, ct);
                return created ? (IResult)TypedResults.Created($"/api/v1/veterans/cases/{id}", r) : TypedResults.Ok(r);
            })
            .WithName("createVeteranRequest")
            .WithDescription(Created + "Тема з довідника, назва до 120 символів, наступна дія необов'язкова (без неї nextActionMissing = true). " +
                             "Коди: veteran_case_not_found (404), veteran_case_closed (409), veteran_assignee_invalid (422), validation (422).")
            .Produces<VeteranRequestDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .RequireSupport().RequirePermission(VeteransPermissionCodes.CaseWrite)
            .LogCaseBeforeReplay()
            .WithIdempotency(required: false);

        g.MapPut("/requests/{id:guid}", (Guid id, VeteranRequestUpdateRequest body, VeteranRequestService s, CancellationToken ct) => s.Update(id, body, ct))
            .WithName("updateVeteranRequest")
            .WithDescription("Тема й назва запиту з версією. Коди: veteran_request_not_found (404), veteran_request_version_conflict (409), veteran_request_closed (409).")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .RequireSupport().RequirePermission(VeteransPermissionCodes.CaseWrite);

        g.MapPut("/requests/{id:guid}/next-action", (Guid id, VeteranNextActionRequest body, VeteranRequestService s, CancellationToken ct) => s.SetNextAction(id, body, ct))
            .WithName("setVeteranRequestNextAction")
            .WithDescription("Наступна дія: що зробити, хто (assigneeUserId — користувач з veterans.case.write в області картки, або assigneeLabel — текстова роль без повідомлення) і до коли. " +
                             "Порожній text очищає дію. Коди: veteran_assignee_invalid (422), veteran_request_closed (409), veteran_request_version_conflict (409).")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .RequireSupport().RequirePermission(VeteransPermissionCodes.CaseWrite);

        g.MapPost("/requests/{id:guid}/status", (Guid id, VeteranRequestStatusRequest body, VeteranRequestService s, CancellationToken ct) => s.ChangeStatus(id, body, ct))
            .WithName("changeVeteranRequestStatus")
            .WithDescription("Зміна статусу запиту. done вимагає outcome (resolved, not_resolved, withdrawn); done і cancelled очищають наступну дію й кінцеві. " +
                             "Коди: veteran_request_closed (409), veteran_request_version_conflict (409), validation (422).")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .RequireSupport().RequirePermission(VeteransPermissionCodes.CaseWrite);

        // ---- Підказки з військового обліку (PR 2, ADR-0020) ----

        g.MapGet("/suggestions", (string? status, string? cursor, VeteranSuggestionService s, CancellationToken ct) => s.List(status, cursor, ct))
            .WithName("listVeteranSuggestions")
            .WithDescription("Підказки з військового обліку в області (veterans.suggestion.handle): вид (offer_support, serving, update_category), зміна (mobilized, demobilized), " +
                             "дата й підрозділ — без ПІБ, ТЦК, бронювання й реквізитів. status: open (за замовчуванням), accepted, dismissed; від нових до старих, сторінки по 25. " +
                             "Рядок журналу доступу (veteran_suggestion, list) зберігається до відповіді: збій журналу — 503 access_log_unavailable без даних. 422 validation — невідомий статус.")
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireMilitaryLink().RequirePermission(VeteransPermissionCodes.SuggestionHandle);

        g.MapPost("/suggestions/{id:guid}/person/read", (Guid id, VeteranSuggestionService s, CancellationToken ct) => s.ReadPerson(id, ct))
            .WithName("readVeteranSuggestionPerson")
            .WithDescription("Ім'я, підрозділ, посада й робочий email особи підказки окремою дією (veterans.case.reveal і veterans.suggestion.handle; область — їх перетин). " +
                             "Чужа й неіснуюча — однаковий 404 veteran_suggestion_not_found. Рядок журналу доступу (view_person) зберігається до читання імені: " +
                             "збій журналу — 503 access_log_unavailable без імені.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireMilitaryLink().RequirePermission(VeteransPermissionCodes.SuggestionHandle).RequirePermission(VeteransPermissionCodes.CaseReveal);

        g.MapPost("/suggestions/{id:guid}/accept", (Guid id, VeteranSuggestionAcceptRequest body, [FromHeader(Name = IdempotencyEndpointExtensions.HeaderName)] string? idempotencyKey,
                VeteranSuggestionService s, CancellationToken ct) => s.Accept(id, body, ct))
            .WithName("acceptVeteranSuggestion")
            .WithDescription("Повторний POST із тим самим Idempotency-Key повертає ту саму відповідь 200 із заголовком Idempotency-Replayed: true і нічого не змінює. " +
                             "offer_support і serving: тіло як у createVeteranCase, картка створюється лише з датою згоди (без неї 400 validation), source = military_suggestion, " +
                             "категорія за замовчуванням — demobilized чи serving. update_category: version картки обов'язкова (400), змінюється лише категорія. " +
                             "Коди: veteran_suggestion_not_found (404), veteran_suggestion_handled (409), veteran_person_not_found (404), veteran_case_not_found (404), " +
                             "veteran_case_exists (409), veteran_case_closed (409), veteran_case_version_conflict (409), veteran_coordinator_invalid (422), validation (400, 422), " +
                             "access_log_unavailable (503).")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireMilitaryLink().RequirePermission(VeteransPermissionCodes.SuggestionHandle).RequirePermission(VeteransPermissionCodes.CaseWrite)
            .LogSuggestionBeforeReplay()
            .WithIdempotency(required: false);

        g.MapPost("/suggestions/{id:guid}/dismiss", (Guid id, VeteranSuggestionDismissRequest body, VeteranSuggestionService s, CancellationToken ct) => s.Dismiss(id, body, ct))
            .WithName("dismissVeteranSuggestion")
            .WithDescription("Відхилення підказки з причиною (not_needed, declined, duplicate, other). Коди: veteran_suggestion_not_found (404), veteran_suggestion_handled (409), " +
                             "validation (422), access_log_unavailable (503).")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireMilitaryLink().RequirePermission(VeteransPermissionCodes.SuggestionHandle);
    }

    /// <summary>
    /// Перед фільтром ідемпотентності прийняття підказки: лише коли сховище (ADR-0019) уже має завершену відповідь на (виконавець, <c>Idempotency-Key</c>) цієї
    /// операції — область підказки (404) і рядки журналу доступу (підказка, картка з відповіді, якщо користувач її бачить) до повтору збереженої відповіді.
    /// Перший запит із ключем журнал пише сам обробник.
    /// </summary>
    private static TBuilder LogSuggestionBeforeReplay<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder
    {
        builder.AddEndpointFilter(async (ctx, next) =>
        {
            var http = ctx.HttpContext;
            var header = http.Request.Headers[IdempotencyEndpointExtensions.HeaderName];
            if (header.Count == 1
                && Guid.TryParse(Convert.ToString(http.Request.RouteValues["id"], System.Globalization.CultureInfo.InvariantCulture), out var id)
                && IdempotencyActor.Of(http.RequestServices.GetRequiredService<ICurrentActor>()) is { } actor
                && http.GetEndpoint()?.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName is { } operation
                && await http.RequestServices.GetRequiredService<IIdempotencyStore>().FindCompleted(actor, header.ToString(), operation, http.RequestAborted) is { } stored)
                await http.RequestServices.GetRequiredService<VeteranSuggestionService>().EnsureLoggedBeforeReplay(id, stored, http.RequestAborted);
            return await next(ctx);
        });
        return builder;
    }

    /// <summary>
    /// Тогли супроводу й підказок і юридичні замки (Veterans:PersonalSupport:Approval, Veterans:MilitaryLink:Approval): без них ендпоінт поводиться як вимкнений (404).
    /// </summary>
    private static TBuilder RequireMilitaryLink<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder
    {
        builder.WithMetadata(new RequireFeatureMetadata(VeteransFeatureKeys.MilitaryLink));
        builder.AddEndpointFilter(async (ctx, next) =>
        {
            var gate = ctx.HttpContext.RequestServices.GetRequiredService<VeteransGate>();
            if (!await gate.IsMilitaryLinkOn(ctx.HttpContext.RequestAborted)) throw new NotFoundException("feature_disabled", "Функцію вимкнено.");
            return await next(ctx);
        });
        return builder;
    }

    /// <summary>
    /// Перед фільтром ідемпотентності: з <c>Idempotency-Key</c> права й область картки (404) і рядок <c>view</c> в журналі доступу пишуться до того, як платформа
    /// поверне збережену відповідь (нотатку чи запит). Без ключа — лише обробник (той самий рядок, один на запит).
    /// </summary>
    private static TBuilder LogCaseBeforeReplay<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder
    {
        builder.AddEndpointFilter(async (ctx, next) =>
        {
            var http = ctx.HttpContext;
            if (http.Request.Headers.ContainsKey(IdempotencyEndpointExtensions.HeaderName)
                && Guid.TryParse(Convert.ToString(http.Request.RouteValues["id"], System.Globalization.CultureInfo.InvariantCulture), out var id))
                await http.RequestServices.GetRequiredService<VeteranCaseService>().EnsureWritableAndLogged(id, http.RequestAborted);
            return await next(ctx);
        });
        return builder;
    }

    /// <summary>Тогл супроводу й юридичний замок: без висновку юриста поза Local, CI і Testing ендпоінт поводиться як вимкнений (404).</summary>
    private static TBuilder RequireSupport<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder
    {
        builder.WithMetadata(new RequireFeatureMetadata(VeteransFeatureKeys.Support));
        builder.AddEndpointFilter(async (ctx, next) =>
        {
            var gate = ctx.HttpContext.RequestServices.GetRequiredService<VeteransGate>();
            if (!await gate.IsSupportOn(ctx.HttpContext.RequestAborted)) throw new NotFoundException("feature_disabled", "Функцію вимкнено.");
            return await next(ctx);
        });
        return builder;
    }
}
