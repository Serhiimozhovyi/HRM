using Hrm.Modules.Psychology.Application;
using Hrm.Platform.Domain;
using Hrm.Platform.Security;

namespace Hrm.Modules.Psychology.Endpoints;

internal static class PsychEndpointExtensions
{
    /// <summary>
    /// Тогл <c>psych</c> (404, коли вимкнено), потім готовність модуля (503, коли ключі чи ізоляція ролей БД порушені) і
    /// <c>Cache-Control: no-store</c> для всіх відповідей: у кеші браузера чи проксі даних служби бути не повинно.
    /// </summary>
    public static RouteHandlerBuilder RequirePsych(this RouteHandlerBuilder builder, params string[] extraFeatures)
    {
        builder.RequireFeature(PsychologyModule.Main.Key);
        foreach (var key in extraFeatures) builder.RequireFeature(key);
        builder.AddEndpointFilter(async (ctx, next) =>
        {
            ctx.HttpContext.Response.Headers.CacheControl = "no-store";
            var availability = ctx.HttpContext.RequestServices.GetRequiredService<PsychAvailability>();
            if (await availability.Problem(ctx.HttpContext.RequestAborted) is { } problem)
                throw new AppException(problem, "Психологічна підтримка тимчасово недоступна.", StatusCodes.Status503ServiceUnavailable);
            return await next(ctx);
        });
        return builder;
    }
}

public sealed record SlotDto(Guid Id, Guid StaffId, DateTimeOffset StartsAt, DateTimeOffset EndsAt, IReadOnlyList<string> Formats, string Status);

internal static class PsychEndpoints
{
    public static void Map(IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/psych").WithTags("Psychology");
        MapSelf(g.MapGroup("/my"));
        MapWorkspace(g);
        MapStaff(g);
        MapAssessments(g.MapGroup("/assessments"));
        MapGroups(g.MapGroup("/groups"));
        MapMaterials(g);

        g.MapGet("/stats", (string? period, DateOnly? from, StatsService s, CancellationToken ct) => s.Get(period, from, ct))
            .WithName("getPsychStats")
            .RequirePermission(PsychologyPermissions.StatsRead)
            .RequirePsych(PsychologyModule.Stats.Key);

        // Звіти (БВ-12, БВ-19): два шляхи — два права; профіль визначає сервер, а не клієнт.
        g.MapGet("/reports/{code}", (string code, string? period, DateOnly? from, DateOnly? to, bool? mine, ReportsService s, CancellationToken ct) =>
                s.ForService(code, period, from, to, mine == true, ct))
            .WithName("getPsychServiceReport")
            .WithDescription("Звіт служби: головному психологу — уся служба (малі групи приховано) або власна діяльність (mine=true), психологу — лише власна. " +
                             "code: consultations, diagnostics, interviews, bst, trainings, activity. period: month, quarter, year; для власної діяльності ще week і custom (from, to). " +
                             "Перегляд пишеться в журнал доступу до відповіді: збій — 503 access_log_unavailable.")
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequirePermission(PsychologyPermissions.Workspace)
            .RequirePsych(PsychologyModule.Reports.Key);
        g.MapGet("/stats/reports/{code}", (string code, string? period, DateOnly? from, ReportsService s, CancellationToken ct) => s.ForHr(code, period, from, ct))
            .WithName("getPsychHrReport")
            .WithDescription("Звіт для HR і керівництва: агрегати підприємств області (підрозділи — лише в консультаціях) з порогом малих груп; без психологів, вакансій і етапів ветерана. " +
                             "Перегляд пишеться в журнал доступу до відповіді: збій — 503 access_log_unavailable.")
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequirePermission(PsychologyPermissions.StatsRead)
            .RequirePsych(PsychologyModule.Stats.Key, PsychologyModule.Reports.Key);

        // Експорт (БВ-20): ті самі права й той самий агрегат, що й перегляд.
        const string exported = "Файл xlsx або pdf з тими самими таблицями, що й перегляд. Вивантаження з хешем файлу пишеться в журнал до відповіді: збій — 503 access_log_unavailable. " +
                                "Понад psych.reports.export-per-hour за годину — 429 report_export_limit.";
        g.MapPost("/reports/{code}/export", async (string code, ReportExportRequest r, ReportsService s, CancellationToken ct) => File(await s.ExportForService(code, r, ct)))
            .WithName("exportPsychServiceReport").WithDescription("Експорт звіту служби. " + exported)
            .Produces<byte[]>(StatusCodes.Status200OK, "application/octet-stream")
            .ProducesProblem(StatusCodes.Status429TooManyRequests).ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequirePermission(PsychologyPermissions.Workspace)
            .RequirePsych(PsychologyModule.Reports.Key);
        g.MapPost("/stats/reports/{code}/export", async (string code, ReportExportRequest r, ReportsService s, CancellationToken ct) => File(await s.ExportForHr(code, r, ct)))
            .WithName("exportPsychHrReport").WithDescription("Експорт звіту для HR. " + exported)
            .Produces<byte[]>(StatusCodes.Status200OK, "application/octet-stream")
            .ProducesProblem(StatusCodes.Status429TooManyRequests).ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequirePermission(PsychologyPermissions.StatsRead)
            .RequirePsych(PsychologyModule.Stats.Key, PsychologyModule.Reports.Key);
    }

    private static IResult File(ReportFile file) => Results.File(file.Content, file.ContentType, file.Name);

    private static IResult Calendar(string ics) =>
        Results.File(System.Text.Encoding.UTF8.GetBytes(ics), Hrm.Platform.Calendar.CalendarFile.ContentType, CareCalendar.FileName);

    private static void MapSelf(RouteGroupBuilder g)
    {
        const string perm = PsychologyPermissions.BookingSelf;
        var self = PsychologyModule.SelfBooking.Key;

        g.MapGet("/consent", (SelfBookingService s, CancellationToken ct) => s.Consent(ct))
            .WithName("getPsychConsent").RequirePermission(perm).RequirePsych(self);
        g.MapGet("/staff", (SelfBookingService s, CancellationToken ct) => s.Staff(ct))
            .WithName("listPsychStaffPublic").RequirePermission(perm).RequirePsych(self);
        g.MapGet("/slots", (Guid? staffId, string? format, DateTimeOffset? from, DateTimeOffset? to, SelfBookingService s, CancellationToken ct) =>
                s.FreeSlots(staffId, format, from, to, ct))
            .WithName("listPsychFreeSlots").RequirePermission(perm).RequirePsych(self);
        g.MapGet("/bookings", (SelfBookingService s, CancellationToken ct) => s.My(ct))
            .WithName("listMyPsychBookings").RequirePermission(perm).RequirePsych(self);
        g.MapPost("/bookings", async (CreateBookingRequest r, SelfBookingService s, CancellationToken ct) =>
            {
                var created = await s.Create(r, ct);
                return TypedResults.Created($"/api/v1/psych/my/bookings/{created.Id}", created);
            })
            .WithName("createPsychBooking").RequirePermission(perm).RequirePsych(self);
        g.MapPost("/bookings/{id:guid}/reschedule", (Guid id, RescheduleRequest r, SelfBookingService s, CancellationToken ct) => s.Reschedule(id, r, ct))
            .WithName("reschedulePsychBooking").RequirePermission(perm).RequirePsych(self);
        g.MapPost("/bookings/{id:guid}/cancel", async (Guid id, SelfBookingService s, CancellationToken ct) =>
            {
                await s.Cancel(id, ct);
                return TypedResults.NoContent();
            })
            .WithName("cancelMyPsychBooking").RequirePermission(perm).RequirePsych(self);
        const string calendar = "Файл календаря (.ics) з нейтральною назвою: лише час, без слів про службу, назви, місця й посилання. Рядок журналу (дія клієнта) " +
                                "зберігається до відповіді: збій — 503 access_log_unavailable. ";
        g.MapGet("/bookings/{id:guid}/calendar", async (Guid id, SelfBookingService s, CancellationToken ct) => Calendar(await s.Calendar(id, ct)))
            .WithName("getMyPsychBookingCalendar")
            .WithDescription(calendar + "404 — чужий запис; 409 booking_not_active.")
            .Produces<byte[]>(StatusCodes.Status200OK, "application/octet-stream")
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequirePermission(perm).RequirePsych(self);

        // Самозапис на групові заходи (TDD «Психологія, зріз 3», PR 3): тогли psych.groups і psych.groups.self-registration.
        var groups = new[] { PsychologyModule.Groups.Key, PsychologyModule.GroupsSelfRegistration.Key };
        g.MapGet("/groups", (SelfGroupService s, CancellationToken ct) => s.My(ct))
            .WithName("listMyPsychGroups")
            .WithDescription("Анонсовані заходи своєї аудиторії з вільними місцями й власна участь. Опис і посилання — лише зареєстрованому; " +
                             "рядок журналу (дія клієнта) зберігається до розшифрування: збій — 503 access_log_unavailable.")
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequirePermission(perm).RequirePsych(groups);
        g.MapPost("/groups/{id:guid}/register", async (Guid id, RegisterGroupRequest r, SelfGroupService s, CancellationToken ct) =>
            {
                var created = await s.Register(id, r, ct);
                return TypedResults.Created($"/api/v1/psych/my/groups/{id}", created);
            })
            .WithName("registerMyPsychGroup")
            .WithDescription("Реєстрація зі згодою: 201 registered або waitlisted (лист очікування за тоглом psych.groups.waitlist). " +
                             "404 — захід не анонсовано, без самозапису чи не для вашої аудиторії; 409 group_full (без листа очікування), already_registered; " +
                             "422 registration_closed, consent_required.")
            .RequirePermission(perm).RequirePsych(groups);
        g.MapPost("/groups/{id:guid}/cancel", async (Guid id, SelfGroupService s, CancellationToken ct) =>
            {
                await s.Cancel(id, ct);
                return TypedResults.NoContent();
            })
            .WithName("cancelMyPsychGroup")
            .WithDescription("Скасувати власний самозапис, вийти з листа очікування чи відмовитися від запропонованого місця (місце — наступному в черзі). " +
                             "404 — немає участі; 409 group_closed, participation_not_cancellable; 422 added_by_staff (участь додав психолог), too_late_to_change (пізніше psych.groups.cancel-min-hours до початку).")
            .RequirePermission(perm).RequirePsych(groups);
        g.MapGet("/groups/{id:guid}/calendar", async (Guid id, SelfGroupService s, CancellationToken ct) => Calendar(await s.Calendar(id, ct)))
            .WithName("getMyPsychGroupCalendar")
            .WithDescription(calendar + "404 — немає підтвердженого місця; 409 group_closed.")
            .Produces<byte[]>(StatusCodes.Status200OK, "application/octet-stream")
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequirePermission(perm).RequirePsych(groups);
        g.MapPost("/groups/{id:guid}/accept-offer", (Guid id, SelfGroupService s, CancellationToken ct) => s.AcceptOffer(id, ct))
            .WithName("acceptMyPsychGroupOffer")
            .WithDescription("Прийняти запропоноване місце до offerExpiresAt. 404 — немає участі; 409 no_offer, offer_expired, group_closed.")
            .RequirePermission(perm).RequirePsych(groups);

        // Анонімне опитування після заходу (TDD «Психологія, зріз 3», PR 5; ADR-0027): тогли psych.groups і psych.groups.feedback.
        // Id заходу — у тілі, не в шляху: шлях потрапляє в журнали запитів і трасування (вимога до інфраструктури — ADR-0027).
        var feedback = new[] { PsychologyModule.Groups.Key, PsychologyModule.GroupFeedback.Key };
        g.MapGet("/group-feedback", (GroupFeedbackService s, CancellationToken ct) => s.Pending(ct))
            .WithName("listMyPsychGroupFeedback")
            .WithDescription("Опитування, що чекають на відповідь: власні заходи зі статусом «був» і відкритим вікном, на які ще не відповіли.")
            .RequirePermission(perm).RequirePsych(feedback);
        g.MapPost("/group-feedback", async (GroupFeedbackRequest r, GroupFeedbackService s, CancellationToken ct) =>
            {
                await s.Submit(r, ct);
                return TypedResults.NoContent();
            })
            .WithName("submitPsychGroupFeedback")
            .WithDescription("Анонімна відповідь (eventId, 1–5, коментар за тоглом psych.groups.feedback-comments): один раз, лише «був», у вікні. " +
                             "404 — не учасник; 409 feedback_done; 422 feedback_closed, comments_disabled, validation.")
            .RequirePermission(perm).RequirePsych(feedback);
    }

    /// <summary>
    /// Бібліотека матеріалів (БВ-16). Id матеріалу для файлу — у тілі POST, не в шляху: інакше журнал запитів показував би, хто що
    /// відкрив (як у ADR-0027). Перегляд працівником не пишеться нікуди.
    /// </summary>
    private static void MapMaterials(RouteGroupBuilder g)
    {
        var feature = PsychologyModule.Materials.Key;
        const string read = PsychologyPermissions.BookingSelf;
        g.MapGet("/my/materials", (MaterialService s, CancellationToken ct) => s.Published(ct))
            .WithName("listMyPsychMaterials").WithDescription("Опубліковані матеріали. Читання не фіксується.")
            .RequirePermission(read).RequirePsych(feature);
        g.MapPost("/my/materials/file", async (MaterialFileRequest r, MaterialService s, CancellationToken ct) => File(await s.OpenPublished(r, ct)))
            .WithName("downloadMyPsychMaterialFile")
            .WithDescription("Файл опублікованого матеріалу; id — у тілі, щоб не потрапляв у журнали запитів. Читання не фіксується. 404 — не опубліковано або без файлу.")
            .Produces<byte[]>(StatusCodes.Status200OK, "application/octet-stream")
            .RequirePermission(read).RequirePsych(feature);

        const string perm = PsychologyPermissions.Workspace;
        var m = g.MapGroup("/materials");
        m.MapGet("", (MaterialService s, CancellationToken ct) => s.List(ct))
            .WithName("listPsychMaterials").RequirePermission(perm).RequirePsych(feature);
        m.MapPost("", async (MaterialRequest r, MaterialService s, CancellationToken ct) =>
            {
                var created = await s.Create(r, ct);
                return TypedResults.Created($"/api/v1/psych/materials/{created.Id}", created);
            })
            .WithName("createPsychMaterial").RequirePermission(perm).RequirePsych(feature);
        m.MapPut("/{id:guid}", (Guid id, MaterialRequest r, MaterialService s, CancellationToken ct) => s.Update(id, r, ct))
            .WithName("updatePsychMaterial")
            .WithDescription("Змінити матеріал (version обов'язкова). 409 — змінено іншим або в архіві; 422 material_empty, topic_inactive.")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequirePermission(perm).RequirePsych(feature);
        m.MapPost("/{id:guid}/publish", (Guid id, MaterialService s, CancellationToken ct) => s.Publish(id, ct))
            .WithName("publishPsychMaterial").WithDescription("Показати працівникам, зокрема повернути з архіву. 409 — вже опубліковано; 422 material_empty.")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequirePermission(perm).RequirePsych(feature);
        m.MapPost("/{id:guid}/archive", (Guid id, MaterialService s, CancellationToken ct) => s.Archive(id, ct))
            .WithName("archivePsychMaterial").ProducesProblem(StatusCodes.Status409Conflict)
            .RequirePermission(perm).RequirePsych(feature);
        m.MapPost("/{id:guid}/file", async (Guid id, IFormFile? file, MaterialService s, CancellationToken ct) =>
            {
                if (file is null) throw new AppException("file_required", "Додайте файл.", StatusCodes.Status400BadRequest);
                await using var stream = file.OpenReadStream();
                return await s.Upload(id, stream, file.FileName, file.ContentType, ct);
            })
            .WithName("uploadPsychMaterialFile")
            .WithDescription("Додати або замінити файл: pdf, docx, jpg, png з перевіркою антивірусом.")
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaterialUploadLimit))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestFormLimitsAttribute { MultipartBodyLengthLimit = MaterialUploadLimit })
            .Accepts<IFormFile>("multipart/form-data")
            .DisableAntiforgery()
            .RequirePermission(perm).RequirePsych(feature);
        m.MapDelete("/{id:guid}/file", (Guid id, MaterialService s, CancellationToken ct) => s.RemoveFile(id, ct))
            .WithName("deletePsychMaterialFile").RequirePermission(perm).RequirePsych(feature);
        m.MapPost("/file", async (MaterialFileRequest r, MaterialService s, CancellationToken ct) => File(await s.OpenForStaff(r, ct)))
            .WithName("downloadPsychMaterialFile")
            .Produces<byte[]>(StatusCodes.Status200OK, "application/octet-stream")
            .RequirePermission(perm).RequirePsych(feature);
    }

    private const long MaterialUploadLimit = 32L * 1024 * 1024;

    private static IResult File(Hrm.Modules.Files.Contracts.FileContent file) => Results.File(file.Content, file.ContentType, file.Name);

    private static void MapWorkspace(RouteGroupBuilder g)
    {
        const string perm = PsychologyPermissions.Workspace;

        g.MapGet("/dashboard", (PsychReadService s, CancellationToken ct) => s.Dashboard(ct))
            .WithName("getPsychDashboard").RequirePermission(perm).RequirePsych();
        g.MapGet("/schedule", (Guid? staffId, DateTimeOffset from, DateTimeOffset to, ScheduleService s, CancellationToken ct) => s.Schedule(staffId, from, to, ct))
            .WithName("getPsychSchedule").RequirePermission(perm).RequirePsych();
        g.MapPost("/slots", async (CreateSlotRequest r, ScheduleService s, CancellationToken ct) =>
            {
                var slot = await s.CreateSlot(r, ct);
                return TypedResults.Created($"/api/v1/psych/slots/{slot.Id}", new SlotDto(slot.Id, slot.StaffId, slot.StartsAt, slot.EndsAt, slot.Formats, slot.Status));
            })
            .WithName("createPsychSlot").RequirePermission(perm).RequirePsych();
        g.MapPost("/slots/pattern", (SlotPatternRequest r, ScheduleService s, CancellationToken ct) => s.CreatePattern(r, ct))
            .WithName("createPsychSlotPattern").RequirePermission(perm).RequirePsych();
        g.MapDelete("/slots/{id:guid}", async (Guid id, ScheduleService s, CancellationToken ct) =>
            {
                await s.DeleteSlot(id, ct);
                return TypedResults.NoContent();
            })
            .WithName("deletePsychSlot").RequirePermission(perm).RequirePsych();
        g.MapPost("/bookings/{id:guid}/cancel", async (Guid id, ScheduleService s, CancellationToken ct) =>
            {
                await s.CancelByStaff(id, ct);
                return TypedResults.NoContent();
            })
            .WithName("cancelPsychBookingByStaff").RequirePermission(perm).RequirePsych();
        g.MapGet("/bookings/{id:guid}/move-slots", (Guid id, ScheduleService s, CancellationToken ct) => s.MoveSlots(id, ct))
            .WithName("listPsychMoveSlots")
            .WithDescription("Вільні слоти психолога цього запису з тим самим форматом (власник запису або головний; іншим — 404).")
            .RequirePermission(perm).RequirePsych();
        g.MapPost("/bookings/{id:guid}/move", async (Guid id, MoveBookingRequest r, ScheduleService s, CancellationToken ct) =>
            {
                await s.Move(id, r, ct);
                return TypedResults.NoContent();
            })
            .WithName("movePsychBookingByStaff")
            .WithDescription("Перенести запис на інший вільний слот того самого психолога; працівник отримує нейтральне повідомлення про новий час. " +
                             "404 — чужий запис чи слот; 409 booking_not_active, booking_started, slot_taken; 422 same_slot, slot_in_past, format_not_offered.")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequirePermission(perm).RequirePsych();
        g.MapPost("/bookings/{id:guid}/no-show", async (Guid id, ScheduleService s, CancellationToken ct) =>
            {
                await s.NoShow(id, ct);
                return TypedResults.NoContent();
            })
            .WithName("markPsychBookingNoShow").RequirePermission(perm).RequirePsych();
        g.MapPut("/bookings/{id:guid}/meeting-link", async (Guid id, MeetingLinkRequest r, ScheduleService s, CancellationToken ct) =>
            {
                await s.SetMeetingLink(id, r, ct);
                return TypedResults.NoContent();
            })
            .WithName("setPsychMeetingLink").RequirePermission(perm).RequirePsych();

        g.MapGet("/org/employees", (string? q, ConsultationService s, CancellationToken ct) => s.SearchOrg(q, ct))
            .WithName("searchPsychOrgEmployees").RequirePermission(perm).RequirePsych();
        g.MapGet("/topics", (ConsultationService s, CancellationToken ct) => s.Topics(ct))
            .WithName("listPsychTopics").RequirePermission(perm).RequirePsych();

        g.MapPost("/consultations", async (CreateConsultationRequest r, ConsultationService s, CancellationToken ct) =>
            {
                var created = await s.Create(r, ct);
                return TypedResults.Created($"/api/v1/psych/consultations/{created.Id}", created);
            })
            .WithName("createPsychConsultation").RequirePermission(perm).RequirePsych();
        g.MapGet("/consultations", (DateOnly? from, DateOnly? to, string? status, string? topic, Guid? staffId, ConsultationService s, CancellationToken ct) =>
                s.List(from, to, status, topic, staffId, ct))
            .WithName("listPsychConsultations").RequirePermission(perm).RequirePsych();
        g.MapGet("/consultations/{id:guid}", (Guid id, ConsultationService s, CancellationToken ct) => s.Get(id, ct))
            .WithName("getPsychConsultation").RequirePermission(perm).RequirePsych();
        g.MapPut("/consultations/{id:guid}", (Guid id, UpdateConsultationRequest r, ConsultationService s, CancellationToken ct) => s.Update(id, r, ct))
            .WithName("updatePsychConsultation").RequirePermission(perm).RequirePsych();
        // POST з тілом, а не GET ?reason=: причина перегляду чужих нотаток не потрапляє в URL (журнали проксі, історія браузера).
        g.MapPost("/consultations/{id:guid}/notes/read", (Guid id, ReadNotesRequest? r, ConsultationService s, CancellationToken ct) => s.GetNotes(id, r?.Reason, ct))
            .WithName("readPsychConsultationNotes")
            .WithDescription("Нотатки консультації. Рядок журналу доступу зберігається до розшифрування: збій журналу — 503 access_log_unavailable без тексту.")
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequirePermission(perm).RequirePsych();
        g.MapPut("/consultations/{id:guid}/notes", async (Guid id, NotesRequest r, ConsultationService s, CancellationToken ct) =>
            {
                await s.SetNotes(id, r, ct);
                return TypedResults.NoContent();
            })
            .WithName("setPsychConsultationNotes").RequirePermission(perm).RequirePsych();
        g.MapPost("/consultations/{id:guid}/finalize", (Guid id, ConsultationService s, CancellationToken ct) => s.Finalize(id, ct))
            .WithName("finalizePsychConsultation").RequirePermission(perm).RequirePsych();
        g.MapPost("/clients/{id:guid}/name/read", (Guid id, ConsultationService s, CancellationToken ct) => s.ReadName(id, ct))
            .WithName("readPsychClientName")
            .WithDescription("Ім'я клієнта й знімок Org окремим запитом (тогл psych.names-on-demand; вимкнено — 404). Рядок view_name у журналі доступу " +
                             "зберігається до розшифрування: збій журналу — 503 access_log_unavailable без імені. Відкрити може психолог, у якого з клієнтом " +
                             "є запис чи консультація, і головний психолог; іншим і для неіснуючого клієнта — однаковий 404.")
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequirePermission(perm).RequirePsych(PsychologyModule.NamesOnDemand.Key);
        g.MapGet("/clients/{id:guid}/history", (Guid id, ConsultationService s, CancellationToken ct) => s.ClientHistory(id, ct))
            .WithName("getPsychClientHistory").RequirePermission(perm).RequirePsych();

        g.MapGet("/access-log", (DateTimeOffset? from, DateTimeOffset? to, Guid? entityId, string? entityType, PsychReadService s, CancellationToken ct) =>
                s.AccessLog(from, to, entityId, entityType, ct))
            .WithName("listPsychAccessLog").RequirePermission(perm).RequirePsych();
        g.MapGet("/retention/pending", (PsychReadService s, CancellationToken ct) => s.PendingRetention(ct))
            .WithName("listPsychRetentionPending").RequirePermission(perm).RequirePsych();
        g.MapGet("/staff/team", (StaffService s, CancellationToken ct) => s.Team(ct))
            .WithName("listPsychTeam").RequirePermission(perm).RequirePsych();
        g.MapGet("/staff/me", (StaffService s, CancellationToken ct) => s.Me(ct))
            .WithName("getMyPsychProfile").RequirePermission(perm).RequirePsych();
        g.MapPut("/staff/me", (UpdateStaffRequest r, StaffService s, CancellationToken ct) => s.UpdateProfile(null, r, ct))
            .WithName("updateMyPsychProfile").RequirePermission(perm).RequirePsych();
    }

    private static void MapStaff(RouteGroupBuilder g)
    {
        const string perm = PsychologyPermissions.StaffManage;

        g.MapGet("/staff", (StaffService s, CancellationToken ct) => s.List(ct))
            .WithName("listPsychStaff").RequirePermission(perm).RequirePsych();
        g.MapGet("/staff/candidates", (string? q, StaffService s, CancellationToken ct) => s.SearchUsers(q, ct))
            .WithName("searchPsychStaffCandidates").RequirePermission(perm).RequirePsych();
        g.MapPost("/staff", async (AddStaffRequest r, StaffService s, CancellationToken ct) =>
            {
                var created = await s.Add(r, ct);
                return TypedResults.Created($"/api/v1/psych/staff/{created.Id}", created);
            })
            .WithName("addPsychStaff").RequirePermission(perm).RequirePsych();
        g.MapPut("/staff/{id:guid}", (Guid id, UpdateStaffRequest r, StaffService s, CancellationToken ct) => s.UpdateProfile(id, r, ct))
            .WithName("updatePsychStaff").RequirePermission(perm).RequirePsych();
        g.MapDelete("/staff/{id:guid}", async (Guid id, StaffService s, CancellationToken ct) =>
            {
                await s.Deactivate(id, ct);
                return TypedResults.NoContent();
            })
            .WithName("deactivatePsychStaff").RequirePermission(perm).RequirePsych();
    }

    /// <summary>
    /// Картки психодіагностики й співбесід кандидатів (TDD «Психологія, зріз 2», PR 1): дозвіл psych.workspace, тогли psych і psych.assessments,
    /// <see cref="PsychGate"/>. Без ідемпотентності (IdempotencyRules): дублі відсікають унікальний індекс, xmin і стани.
    /// </summary>
    private static void MapAssessments(RouteGroupBuilder g)
    {
        const string perm = PsychologyPermissions.Workspace;
        var feature = PsychologyModule.Assessments.Key;

        g.MapGet("/queue", (AssessmentService s, CancellationToken ct) => s.Queue(ct))
            .WithName("listPsychAssessmentQueue")
            .WithDescription("Заявки на етапі «Перевірка психолога» (наживо з Recruiting) з картками служби. Рядок list (assessment_queue, id карток) " +
                             "зберігається до відповіді: збій журналу — 503 access_log_unavailable.")
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequirePermission(perm).RequirePsych(feature);
        g.MapPost("", async (CreatePsychAssessmentRequest r, AssessmentService s, CancellationToken ct) =>
            {
                var created = await s.Create(r, ct);
                return TypedResults.Created($"/api/v1/psych/assessments/{created.Id}", created);
            })
            .WithName("createPsychAssessment")
            .WithDescription("Картка із заявки (applicationId) або ручна (manualCandidate). 404 — заявки немає; 409 assessment_exists (з assessmentId) — " +
                             "процедура цього виду вже є (іншу процедуру буде додано до наявної картки заявки); 422 application_not_in_psych_check (заявка не є й не була на етапі «Перевірка психолога»), " +
                             "application_closed, consent_required, held_on_in_future, held_on_too_old (старша за строк psych.retention.years), validation.")
            .RequirePermission(perm).RequirePsych(feature);
        g.MapGet("", (DateOnly? from, DateOnly? to, string? status, string? conclusion, string? activityType, Guid? staffId, string? cursor,
                AssessmentService s, CancellationToken ct) => s.List(from, to, status, conclusion, activityType, staffId, cursor, ct))
            .WithName("listPsychAssessments")
            .WithDescription("Картки служби, від пізніших, сторінками по 50 (nextCursor). Із тоглом psych.names-on-demand — без ПІБ і знімка.")
            .RequirePermission(perm).RequirePsych(feature);
        g.MapPost("/{id:guid}/procedures", (Guid id, AddPsychAssessmentProcedureRequest r, AssessmentService s, CancellationToken ct) => s.AddProcedure(id, r, ct))
            .WithName("addPsychAssessmentProcedure")
            .WithDescription("Друга процедура картки (автор процедури картки й головний; іншим — 404). 409 assessment_exists — процедура цього виду вже є; " +
                             "409 concurrency — стара версія; 422 application_closed, consent_required, held_on_in_future, held_on_too_old, validation.")
            .RequirePermission(perm).RequirePsych(feature);
        g.MapGet("/{id:guid}", (Guid id, AssessmentService s, CancellationToken ct) => s.Get(id, ct))
            .WithName("getPsychAssessment")
            .WithDescription("Картка без коментаря й рекомендацій (будь-який психолог служби). Рядок view до розшифрування.")
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequirePermission(perm).RequirePsych(feature);
        g.MapPut("/{id:guid}", (Guid id, UpdatePsychAssessmentRequest r, AssessmentService s, CancellationToken ct) => s.Update(id, r, ct))
            .WithName("updatePsychAssessment")
            .WithDescription("Часткова зміна чернетки процедури (автор і головний; дві процедури в картці — вкажіть procedure, інакше 422 procedure_required): null у activityType, heldOn, conclusion лишає збережене значення; " +
                             "clearConclusion = true прибирає висновок. 409 assessment_final — висновок передано; 409 concurrency — стара версія; " +
                             "422 held_on_in_future, held_on_too_old, validation.")
            .RequirePermission(perm).RequirePsych(feature);
        // POST з тілом: причина перегляду чужого коментаря не потрапляє в URL.
        g.MapPost("/{id:guid}/comment/read", (Guid id, ReadPsychAssessmentCommentRequest? r, AssessmentService s, CancellationToken ct) =>
                s.ReadComment(id, r?.Reason, r?.Procedure, ct))
            .WithName("readPsychAssessmentComment")
            .WithDescription("Коментар і рекомендації для адаптації: автор; головний — з причиною ≥ 10 символів (422 reason_required); іншим — 404. " +
                             "Рядок view_notes зберігається до розшифрування: збій журналу — 503 access_log_unavailable без тексту.")
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequirePermission(perm).RequirePsych(feature);
        g.MapPut("/{id:guid}/comment", (Guid id, UpdatePsychAssessmentCommentRequest r, AssessmentService s, CancellationToken ct) => s.UpdateComment(id, r, ct))
            .WithName("updatePsychAssessmentComment")
            .RequirePermission(perm).RequirePsych(feature);
        g.MapPost("/{id:guid}/finalize", (Guid id, PsychAssessmentVersionRequest r, AssessmentService s, CancellationToken ct) => s.Finalize(id, r.Version, r.Procedure, ct))
            .WithName("finalizePsychAssessment")
            .WithDescription("Передати висновок: 422 conclusion_required, comment_required (для conditional і not_recommended); після передачі картку не редагують.")
            .RequirePermission(perm).RequirePsych(feature);
        g.MapPost("/{id:guid}/amend", (Guid id, AmendPsychAssessmentRequest r, AssessmentService s, CancellationToken ct) => s.Amend(id, r, ct))
            .WithName("amendPsychAssessment")
            .WithDescription("Змінити переданий висновок (автор і головний): нова редакція, причина ≥ 10 символів у журнал (422 reason_required); " +
                             "409 assessment_not_final — висновок ще не передано; 422 nothing_changed — висновок і рекомендації ті самі (редакція не створюється). " +
                             "Прийнята за попередньою редакцією відповідальність втрачає силу.")
            .RequirePermission(perm).RequirePsych(feature);
        g.MapDelete("/{id:guid}", async (Guid id, uint version, string? procedure, AssessmentService s, CancellationToken ct) =>
            {
                await s.Delete(id, version, procedure, ct);
                return TypedResults.NoContent();
            })
            .WithName("deletePsychAssessment")
            .WithDescription("Видалити чернетку (автор і головний), version — xmin картки в query; 409 assessment_final для переданої, 409 concurrency — стара версія.")
            .RequirePermission(perm).RequirePsych(feature);
        g.MapPost("/{id:guid}/candidate/read", (Guid id, AssessmentService s, CancellationToken ct) => s.ReadCandidate(id, ct))
            .WithName("readPsychAssessmentCandidate")
            .WithDescription("ПІБ кандидата й знімок окремим запитом (тогл psych.names-on-demand; вимкнено — 404): автор і головний, іншим — 404. " +
                             "Рядок view_name до розшифрування: збій журналу — 503 access_log_unavailable.")
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequirePermission(perm).RequirePsych(feature, PsychologyModule.NamesOnDemand.Key);
        g.MapGet("/{id:guid}/history", (Guid id, AssessmentService s, CancellationToken ct) => s.History(id, ct))
            .WithName("listPsychCandidateAssessments")
            .WithDescription("Інші картки того самого кандидата (дата, вид, висновок, стан; без коментарів). Рядок list до відповіді.")
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequirePermission(perm).RequirePsych(feature);
    }

    /// <summary>Групові заходи (TDD «Психологія, зріз 3», PR 1): psych.workspace, тогли psych і psych.groups, <see cref="PsychGate"/>.</summary>
    private static void MapGroups(RouteGroupBuilder g)
    {
        const string perm = PsychologyPermissions.Workspace;
        var feature = PsychologyModule.Groups.Key;

        g.MapGet("", (DateTimeOffset? from, DateTimeOffset? to, string? status, string? kind, GroupService s, CancellationToken ct) => s.List(from, to, status, kind, ct))
            .WithName("listPsychGroups")
            .WithDescription("Заходи служби (картки бачить кожен психолог; учасників — ні). Без посилання на зустріч і причини скасування.")
            .RequirePermission(perm).RequirePsych(feature);
        g.MapGet("/enterprises", (GroupService s, CancellationToken ct) => s.Enterprises(ct))
            .WithName("listPsychGroupEnterprises")
            .WithDescription("Підприємства Org для поля «Аудиторія» (id і назва).")
            .RequirePermission(perm).RequirePsych(feature);
        g.MapPost("", async (GroupEventRequest r, GroupService s, CancellationToken ct) =>
            {
                var created = await s.Create(r, ct);
                return TypedResults.Created($"/api/v1/psych/groups/{created.Id}", created);
            })
            .WithName("createPsychGroup")
            .WithDescription("Чернетка заходу. 422 validation.")
            .RequirePermission(perm).RequirePsych(feature);
        g.MapGet("/{id:guid}", (Guid id, GroupService s, CancellationToken ct) => s.Get(id, ct))
            .WithName("getPsychGroup")
            .WithDescription("Картка заходу; посилання й причину скасування бачать ведучий, автор і головний.")
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequirePermission(perm).RequirePsych(feature);
        g.MapPut("/{id:guid}", (Guid id, GroupEventRequest r, GroupService s, CancellationToken ct) => s.Update(id, r, ct))
            .WithName("updatePsychGroup")
            .WithDescription("Зміна картки (ведучий, автор, головний; іншим — 404). 409 capacity_below_taken, group_closed, concurrency.")
            .RequirePermission(perm).RequirePsych(feature);
        g.MapPost("/{id:guid}/copy", async (Guid id, GroupService s, CancellationToken ct) =>
            {
                var created = await s.Copy(id, ct);
                return TypedResults.Created($"/api/v1/psych/groups/{created.Id}", created);
            })
            .WithName("copyPsychGroup")
            .WithDescription("Копія заходу як чернетка без учасників і посилання.")
            .RequirePermission(perm).RequirePsych(feature);
        g.MapPost("/{id:guid}/announce", (Guid id, GroupService s, CancellationToken ct) => s.Announce(id, ct))
            .WithName("announcePsychGroup")
            .WithDescription("Анонс чернетки. 409 group_not_draft; 422 group_in_past.")
            .RequirePermission(perm).RequirePsych(feature);
        g.MapPost("/{id:guid}/cancel", (Guid id, CancelGroupEventRequest r, GroupService s, CancellationToken ct) => s.Cancel(id, r, ct))
            .WithName("cancelPsychGroup")
            .WithDescription("Скасування з причиною (шифрується). 422 reason_required; 409 group_closed.")
            .RequirePermission(perm).RequirePsych(feature);
        g.MapGet("/{id:guid}/participants", (Guid id, GroupService s, CancellationToken ct) => s.Participants(id, ct))
            .WithName("listPsychGroupParticipants")
            .WithDescription("Учасники: ведучий (для зовнішнього ведучого — автор картки) і головний; іншим — 404. Рядок list з id учасників " +
                             "зберігається до відповіді: збій журналу — 503 access_log_unavailable.")
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequirePermission(perm).RequirePsych(feature);
        g.MapPost("/{id:guid}/participants", async (Guid id, AddGroupParticipantRequest r, GroupService s, CancellationToken ct) =>
            {
                var created = await s.AddParticipant(id, r, ct);
                return TypedResults.Created($"/api/v1/psych/groups/{id}/participants/{created.Id}", created);
            })
            .WithName("addPsychGroupParticipant")
            .WithDescription("Додати учасника (clientId | personId | manualClient). 409 group_full, participant_exists, group_closed; 422 consent_required.")
            .RequirePermission(perm).RequirePsych(feature);
        g.MapDelete("/{id:guid}/participants/{participantId:guid}", async (Guid id, Guid participantId, GroupService s, CancellationToken ct) =>
            {
                await s.RemoveParticipant(id, participantId, ct);
                return TypedResults.NoContent();
            })
            .WithName("removePsychGroupParticipant")
            .RequirePermission(perm).RequirePsych(feature);
        g.MapPost("/{id:guid}/attendance", (Guid id, GroupAttendanceRequest r, GroupService s, CancellationToken ct) => s.Attendance(id, r, ct))
            .WithName("savePsychGroupAttendance")
            .WithDescription("Відвідування й підсумок: ведучий (для зовнішнього — автор) і головний; іншим — 404. Переводить у held. " +
                             "422 group_not_started (раніше starts_at), validation; 409 group_closed (скасовано), concurrency (застаріла чи відсутня version повторного збереження).")
            .RequirePermission(perm).RequirePsych(feature);
        g.MapGet("/{id:guid}/feedback", (Guid id, GroupFeedbackService s, CancellationToken ct) => s.Results(id, ct))
            .WithName("getPsychGroupFeedback")
            .WithDescription("Результати опитування: ведучий (для зовнішнього — автор) і головний; іншим — 404. До закриття вікна — 409 feedback_open " +
                             "без кількості; менше psych.stats.min-group відповідей — state too_few. Рядок view до відповіді.")
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequirePermission(perm).RequirePsych(feature, PsychologyModule.GroupFeedback.Key);
    }
}
