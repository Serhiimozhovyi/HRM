using Hrm.Modules.HrAdmin.Application;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Platform.Idempotency;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Mvc;

namespace Hrm.Modules.HrAdmin.Endpoints;

/// <summary>
/// Кадрові події (TDD «hr-events-orders», PR 1–3). Група за тоглом <c>hr-events</c> (вимкнено — 404), кожен ендпоінт — з дозволом; область перевіряє
/// сервіс (чужа подія — 404 <c>hr_event_not_found</c>). Відповіді — <c>Cache-Control: no-store</c>.
/// </summary>
internal static class HrEventEndpoints
{
    private const string Codes =
        "Помилки: 404 hr_event_not_found (поза областю чи немає); 409 version_conflict, invalid_step, hr_event_closed, step_closed_by_source, order_already_propagated, not_manual_origin; " +
        "422 validation (зокрема без version — він обов'язковий у кожній дії), reference_required, reason_required, note_required.";

    /// <summary>
    /// Задачі ІТ після переведення — окремо від <c>/hr-events</c>: журнал подій лишається лише за дозволами <c>hradmin.hr-event.*</c>, а тут дозвіл ІТ.
    /// Відповідь без окладу, номера наказу й приміток.
    /// </summary>
    private static void MapAccessChanges(IEndpointRouteBuilder api)
    {
        var access = api.MapGroup("/access-changes").WithTags("HrEvents").RequireFeature(HrEventFeatureKeys.Module).RequireFeature(HrEventFeatureKeys.AccessChanges);
        access.AddEndpointFilter(async (ctx, next) =>
        {
            ctx.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(ctx);
        });
        access.MapGet("/", (string? status, string? cursor, int? limit, AccessChanges s, CancellationToken ct) => s.List(status, cursor, limit ?? 25, ct))
            .WithName("listAccessChanges")
            .WithDescription("Задачі ІТ «змінити доступи» після зареєстрованого наказу про переведення. status: open (за замовчуванням, від найближчого строку) або done. " +
                             "Область — підрозділ, з якого чи в який переводять.")
            .RequirePermission(AccessChanges.Permission);
        access.MapPost("/{id:guid}/done", (Guid id, HrEventVersionBody body, AccessChanges s, CancellationToken ct) => s.Done(id, body.Version, ct))
            .WithName("completeAccessChange")
            .WithDescription("Позначити, що доступи змінено. 404 access_change_not_found; 409 access_change_closed, version_conflict; 422 validation (без version).")
            .RequirePermission(AccessChanges.Permission);
    }

    public static void Map(IEndpointRouteBuilder api)
    {
        MapAccessChanges(api);
        var g = api.MapGroup("/hr-events").WithTags("HrEvents").RequireFeature(HrEventFeatureKeys.Module);
        g.AddEndpointFilter(async (ctx, next) =>
        {
            ctx.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(ctx);
        });

        g.MapGet("/summary", (HrEventService s, CancellationToken ct) => s.Summary(ct))
            .WithName("getHrEventsSummary")
            .WithDescription("Плитки БВ-6 в області hradmin.hr-event.read: незавершені події, прострочені кроки, бракує документів (прострочений prepare), " +
                             "чекає передачі в 1С (активний onec), розбіжності з 1С.")
            .RequirePermission(HrEventPermissionCodes.Read);

        g.MapGet("/", (string? kind, string? status, string? step, Guid? departmentId, bool? overdue, bool? mismatch, bool? missingDocuments, bool? mine, string? cursor, int? limit,
                    HrEventService s, CancellationToken ct) =>
                s.List(kind, status, step, departmentId, overdue == true, mismatch == true, missingDocuments == true, mine == true, cursor, limit ?? 25, ct))
            .WithName("listHrEvents")
            .WithDescription("Журнал кадрових подій в області (поточний чи цільовий підрозділ). status: live (за замовчуванням: open, in_progress, " +
                             "awaiting_confirmation), all або конкретний статус. step — активний крок. overdue — є прострочений активний крок; missingDocuments — прострочений активний крок prepare (плитка «бракує документів»); mismatch — жива подія з розбіжністю з копією 1С (плитка «Розбіжності»). Сортування: дата події, id; курсор «дата|id». ПІБ і посада — з Org, сум немає.")
            .RequirePermission(HrEventPermissionCodes.Read);

        g.MapGet("/{id:guid}", (Guid id, HrEventService s, CancellationToken ct) => s.Card(id, ct))
            .WithName("getHrEvent")
            .WithDescription("Картка: кроки з термінами, номерами наказів і примітками, попередження (checks), історія й доступні дії. Сум немає. 404 hr_event_not_found.")
            .RequirePermission(HrEventPermissionCodes.Read);

        g.MapGet("/people", (string? search, HrEventLookup s, CancellationToken ct) => s.People(search, ct))
            .WithName("searchHrEventPeople")
            .WithDescription("Пошук особи за ПІБ для ручної події (від 3 символів, до 20): лише область hradmin.hr-event.handle, без самого користувача. " +
                             "Поля — ПІБ, підрозділ, посада, id чинних трудових відносин; окладу й контактів немає.")
            .RequirePermission(HrEventPermissionCodes.Handle);

        g.MapGet("/departments", (HrEventLookup s, CancellationToken ct) => s.Departments(ct))
            .WithName("listHrEventDepartments")
            .WithDescription("Підрозділи області hradmin.hr-event.handle для вибору цільового: id, назва, шлях.")
            .RequirePermission(HrEventPermissionCodes.Handle);

        g.MapPost("/", async (HrEventCreateBody body, [FromHeader(Name = IdempotencyEndpointExtensions.HeaderName)] string? idempotencyKey, HrEventService s,
                    CancellationToken ct) =>
                {
                    var card = await s.Create(body, ct);
                    return TypedResults.Created($"/api/v1/hr-events/{card.Event.Id}", card);
                })
            .WithName("createHrEvent")
            .WithDescription("Ручна кадрова подія для особи з Org (Idempotency-Key обов'язковий, ADR-0019). employmentId — для переведення, зміни окладу й звільнення; " +
                             "для прийому й переведення — цільовий підрозділ чи штатна одиниця (посада необов'язкова). Область — підрозділ трудових відносин " +
                             "(для прийому — цільовий). Коди: 404 hr_event_person_not_found (особа поза областю чи немає), 409 hr_event_duplicate (відкрита подія тієї " +
                             "самої особи й виду з датою ±30 днів серед подій, видимих користувачу; force = true створює), 422 validation.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .RequirePermission(HrEventPermissionCodes.Handle)
            .WithIdempotency(required: true);

        g.MapPost("/sync", (HrEventService s, CancellationToken ct) => s.RunSync(ct))
            .WithName("runHrEventsSync")
            .WithDescription("«Оновити зараз»: синхронізація кадрових подій (фаза requests — події для погоджених запитів HR на переведення чи зміну окладу без " +
                             "передачі, тогл hr-events.requests). Не частіше ніж раз на 60 с: 429 hr_events_sync_too_soon; поки триває інший запуск — 409 " +
                             "hr_events_sync_running. Відповідь: кількість відкритих подій і час.")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .RequirePermission(HrEventPermissionCodes.Handle);

        g.MapPost("/{id:guid}/claim", (Guid id, HrEventVersionBody body, HrEventService s, CancellationToken ct) => s.Claim(id, body.Version, ct))
            .WithName("claimHrEvent").WithDescription("Стати виконавцем події. Уже виконавець — картка без змін (версія та сама, без запису в історії). " + Codes).RequirePermission(HrEventPermissionCodes.Handle);

        g.MapPost("/{id:guid}/steps/{code}/complete", (Guid id, string code, HrEventCompleteBody body, HrEventService s, CancellationToken ct) => s.Complete(id, code, body, ct))
            .WithName("completeHrEventStep")
            .WithDescription("Закрити активний крок. onec — номер (reference) і дата наказу (referenceDate) обов'язкові; docnet — номер документа; confirm після " +
                             "розбіжності — примітка. Номер: до 64 символів, літери, цифри, пробіл, «№», «/», «-», «.», хоча б одна цифра. " +
                             "Дата наказу — не раніше за дату події мінус рік і не пізніше за сьогодні плюс рік (інакше 422 validation). Крок, що чекає " +
                             "адаптера (waiting_adapter), — лише з приміткою (422 note_required). " + Codes)
            .RequirePermission(HrEventPermissionCodes.Handle);

        g.MapPost("/{id:guid}/steps/{code}/skip", (Guid id, string code, HrEventReasonBody body, HrEventService s, CancellationToken ct) => s.Skip(id, code, body, ct))
            .WithName("skipHrEventStep").WithDescription("Пропустити активний крок docnet з причиною (лише його). " + Codes)
            .RequirePermission(HrEventPermissionCodes.Handle);

        g.MapPost("/{id:guid}/steps/{code}/reopen", (Guid id, string code, HrEventVersionBody body, HrEventService s, CancellationToken ct) =>
                s.Reopen(id, code, body.Version, ct))
            .WithName("reopenHrEventStep").WithDescription("Повернути останній виконаний крок, поки подію не завершено. " + Codes)
            .RequirePermission(HrEventPermissionCodes.Handle);

        g.MapPost("/{id:guid}/steps/{code}/retry", (Guid id, string code, HrEventVersionBody body, HrEventService s, CancellationToken ct) =>
                s.Retry(id, code, body.Version, ct))
            .WithName("retryHrEventStep")
            .WithDescription("Повторити крок onec чи docnet, на якому адаптер не впорався (status failed): крок знову активний, наступний запуск hr-events-sync передасть " +
                             "його адаптеру ще раз. Закрити крок вручну можна й без повтору. " + Codes)
            .RequirePermission(HrEventPermissionCodes.Handle);

        g.MapPost("/steps/complete-batch", (HrEventBatchCompleteBody body, [FromHeader(Name = IdempotencyEndpointExtensions.HeaderName)] string? idempotencyKey, HrEventService s,
                    CancellationToken ct) => s.CompleteBatch(body, ct))
            .WithName("completeHrEventSteps")
            .WithDescription("Пакетна позначка «внесено в 1С» (code = onec: reference і referenceDate) чи «підписано в DocNet» (code = docnet: reference) для до " +
                             "hr-events.batch-max подій: items [{ id, version, reference, referenceDate?, note? }]. Кожен елемент — окрема транзакція з правилами " +
                             "completeHrEventStep; результат по кожному: status ok (нова version) чи error з кодом (hr_event_not_found, version_conflict, invalid_step, " +
                             "reference_required, note_required, validation…). Один рядок журналу обмінів (mark). 422 validation — невідомий code, порожній чи завеликий пакет, " +
                             "повтор події. Idempotency-Key — необов'язковий (повтор з тим самим ключем повертає ту саму відповідь).")
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .RequirePermission(HrEventPermissionCodes.Handle)
            .WithIdempotency(required: false);

        g.MapGet("/{id:guid}/package", async (Guid id, string? system, string? format, HrEventPackages p, HttpContext http, CancellationToken ct) =>
                File(http, await p.ExportOne(id, system, format, ct)))
            .WithName("exportHrEventPackage")
            .WithDescription("Пакет наказу однієї події для 1С (system = onec) чи картки DocNet (system = docnet), format = xlsx (за замовчуванням) або json. " +
                             "ПІБ і ключ фізособи з Org; новий оклад (переведення, зміна окладу з запиту HR) — лише з hradmin.hr-event.pay в області події, інакше " +
                             "колонки немає (salary_hidden). Рядок журналу доступу пишеться до видачі: збій — 503 access_log_unavailable без даних. Файл не " +
                             "зберігається (Cache-Control: no-store). Лише для живої події з активним кроком цієї системи. Коди: 404 hr_event_not_found, " +
                             "409 hr_event_package_not_applicable, 422 validation, 503 access_log_unavailable.")
            .Produces<byte[]>(StatusCodes.Status200OK, "application/octet-stream")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequirePermission(HrEventPermissionCodes.Handle);

        g.MapGet("/packages", async (string? system, string? format, string? kind, Guid? departmentId, HrEventPackages p, HttpContext http, CancellationToken ct) =>
                File(http, await p.ExportMany(system, format, kind, departmentId, ct)))
            .WithName("exportHrEventPackages")
            .WithDescription("Пакетне вивантаження: живі події в області handle з активним кроком системи (onec — «Наказ у 1С», docnet — «Підписання в DocNet»), " +
                             "фільтри kind і departmentId, до hr-events.batch-max подій за датою події. Заголовок X-Total-Count — скільки подій підходить усього. " +
                             "Оклад — як в exportHrEventPackage. Коди: 409 hr_event_package_empty, 422 validation, 503 access_log_unavailable.")
            .Produces<byte[]>(StatusCodes.Status200OK, "application/octet-stream")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequirePermission(HrEventPermissionCodes.Handle);

        g.MapGet("/{id:guid}/exchanges", (Guid id, HrEventService s, CancellationToken ct) => s.Exchanges(id, ct))
            .WithName("listHrEventExchanges")
            .WithDescription("Журнал обмінів події з 1С і DocNet (ADR-0011): експорти пакетів, виклики адаптера (submit, poll), позначки, від найновіших, до 200. " +
                             "Лише коди, кількість подій і зовнішній id; кількість подій пакетного рядка — лише його автору (іншим null). 404 hr_event_not_found.")
            .RequirePermission(HrEventPermissionCodes.Handle);

        g.MapPost("/{id:guid}/cancel", (Guid id, HrEventReasonBody body, HrEventService s, CancellationToken ct) => s.Cancel(id, body, ct))
            .WithName("cancelHrEvent").WithDescription("Скасувати з причиною ручну подію без джерела або подію, джерело якої скасовано чи не знайдено. " + Codes)
            .RequirePermission(HrEventPermissionCodes.Handle);
    }

    private static IResult File(HttpContext http, HrEventPackageFile file)
    {
        http.Response.Headers.XContentTypeOptions = "nosniff";
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers["X-Total-Count"] = file.Total.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Results.File(file.Content, file.ContentType, file.FileName);
    }
}
