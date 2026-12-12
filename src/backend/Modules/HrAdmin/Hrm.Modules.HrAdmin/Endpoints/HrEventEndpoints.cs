using Hrm.Modules.HrAdmin.Application;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Platform.Idempotency;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Mvc;

namespace Hrm.Modules.HrAdmin.Endpoints;

/// <summary>
/// Кадрові події (TDD «hr-events-orders», PR 1). Група за тоглом <c>hr-events</c> (вимкнено — 404), кожен ендпоінт — з дозволом; область перевіряє
/// сервіс (чужа подія — 404 <c>hr_event_not_found</c>). Відповіді — <c>Cache-Control: no-store</c>.
/// </summary>
internal static class HrEventEndpoints
{
    private const string Codes =
        "Помилки: 404 hr_event_not_found (поза областю чи немає); 409 version_conflict, invalid_step, hr_event_closed, step_closed_by_source, not_manual_origin; " +
        "422 validation (зокрема без version — він обов'язковий у кожній дії), reference_required, reason_required, note_required.";

    public static void Map(IEndpointRouteBuilder api)
    {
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

        g.MapGet("/", (string? kind, string? status, string? step, Guid? departmentId, bool? overdue, bool? mismatch, bool? mine, string? cursor, int? limit,
                    HrEventService s, CancellationToken ct) =>
                s.List(kind, status, step, departmentId, overdue == true, mismatch == true, mine == true, cursor, limit ?? 25, ct))
            .WithName("listHrEvents")
            .WithDescription("Журнал кадрових подій в області (поточний чи цільовий підрозділ). status: live (за замовчуванням: open, in_progress, " +
                             "awaiting_confirmation), all або конкретний статус. step — активний крок. Сортування: дата події, id; курсор «дата|id». ПІБ і посада — з Org, сум немає.")
            .RequirePermission(HrEventPermissionCodes.Read);

        g.MapGet("/{id:guid}", (Guid id, HrEventService s, CancellationToken ct) => s.Card(id, ct))
            .WithName("getHrEvent")
            .WithDescription("Картка: кроки з термінами, номерами наказів і примітками, попередження (checks), історія й доступні дії. Сум немає. 404 hr_event_not_found.")
            .RequirePermission(HrEventPermissionCodes.Read);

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
                             "Дата наказу — не раніше за дату події мінус рік і не пізніше за сьогодні плюс рік (інакше 422 validation). " + Codes)
            .RequirePermission(HrEventPermissionCodes.Handle);

        g.MapPost("/{id:guid}/steps/{code}/skip", (Guid id, string code, HrEventReasonBody body, HrEventService s, CancellationToken ct) => s.Skip(id, code, body, ct))
            .WithName("skipHrEventStep").WithDescription("Пропустити активний крок docnet з причиною (лише його). " + Codes)
            .RequirePermission(HrEventPermissionCodes.Handle);

        g.MapPost("/{id:guid}/steps/{code}/reopen", (Guid id, string code, HrEventVersionBody body, HrEventService s, CancellationToken ct) =>
                s.Reopen(id, code, body.Version, ct))
            .WithName("reopenHrEventStep").WithDescription("Повернути останній виконаний крок, поки подію не завершено. " + Codes)
            .RequirePermission(HrEventPermissionCodes.Handle);

        g.MapPost("/{id:guid}/cancel", (Guid id, HrEventReasonBody body, HrEventService s, CancellationToken ct) => s.Cancel(id, body, ct))
            .WithName("cancelHrEvent").WithDescription("Скасувати ручну подію без джерела з причиною. " + Codes)
            .RequirePermission(HrEventPermissionCodes.Handle);
    }
}
