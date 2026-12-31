using Hrm.Modules.Development.Application;
using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Development.Domain;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Idempotency;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;

namespace Hrm.Modules.Development.Endpoints;

internal static class DevelopmentEndpoints
{
    // 10 МБ — ліміт файлу імпорту; +1 МБ на службові частини multipart.
    private const long MaxUpload = 11L * 1024 * 1024;

    public static void Map(IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/development").WithTags("Development").RequireFeature(DevelopmentFeatureKeys.Module);
        g.AddEndpointFilter(async (ctx, next) =>
        {
            ctx.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(ctx);
        });

        // ---- Моє навчання ----
        g.MapGet("/me", (LearningViews v, CancellationToken ct) => v.Mine(ct))
            .WithName("getMyLearning").RequirePermission(DevelopmentPermissionCodes.LearningSelf);

        g.MapPost("/me/assignments/{id:guid}/start", (Guid id, LearningAssignments a, CancellationToken ct) => a.Start(id, ct))
            .WithName("startMyLearning").RequirePermission(DevelopmentPermissionCodes.LearningSelf);

        // ---- Команда ----
        g.MapGet("/team/summary", (Guid? departmentId, LearningViews v, CancellationToken ct) => v.TeamSummary(departmentId, ct))
            .WithName("getLearningTeamSummary").RequirePermission(DevelopmentPermissionCodes.TeamRead);

        g.MapGet("/team/effectiveness", (Guid? departmentId, LearningViews v, CancellationToken ct) => v.TeamEffectiveness(departmentId, ct))
            .WithName("getLearningTeamEffectiveness").RequirePermission(DevelopmentPermissionCodes.TeamRead)
            .WithDescription("Години, проходження, популярні курси й середня оцінка заходів команди за 365 днів. averageRating = null — оцінок замало. Код: department_not_found (404).");

        g.MapGet("/team", (Guid? departmentId, string? status, string? q, string? cursor, LearningViews v, CancellationToken ct) => v.Team(departmentId, status, q, cursor, ct))
            .WithName("listLearningTeam").RequirePermission(DevelopmentPermissionCodes.TeamRead);

        // Картка: сам працівник, команда чи адміністратор — вхід за будь-яким із дозволів, далі область (чужий — 404).
        g.MapGet("/people/{personId:guid}", (Guid personId, LearningViews v, CancellationToken ct) => v.Person(personId, ct))
            .WithName("getLearningPerson")
            .RequireAnyPermission(DevelopmentPermissionCodes.LearningSelf, DevelopmentPermissionCodes.TeamRead, DevelopmentPermissionCodes.AssignmentManage);

        g.MapPost("/team/recommendations", (LearningRecommendBody body, LearningAssignments a, CancellationToken ct) => a.Recommend(body, ct))
            .WithName("recommendLearning").RequirePermission(DevelopmentPermissionCodes.AssignTeam);

        g.MapDelete("/team/recommendations/{assignmentId:guid}", async (Guid assignmentId, LearningAssignments a, CancellationToken ct) =>
            {
                await a.CancelRecommendation(assignmentId, ct);
                return Results.NoContent();
            })
            .WithName("cancelLearningRecommendation").RequirePermission(DevelopmentPermissionCodes.AssignTeam);

        // ---- Каталог ----
        g.MapGet("/courses", (string? q, string? direction, string? source, string? status, string? cursor, int? limit, LearningCatalog c, CancellationToken ct) =>
                c.List(q, direction, source, status, cursor, limit, ct))
            .WithName("listLearningCourses").RequirePermission(DevelopmentPermissionCodes.CatalogRead);

        g.MapPost("/courses", (LearningCourseBody body, LearningCatalog c, CancellationToken ct) => c.Create(body, ct))
            .WithName("createLearningCourse").RequirePermission(DevelopmentPermissionCodes.CatalogManage);

        g.MapPut("/courses/{id:guid}", (Guid id, LearningCourseBody body, LearningCatalog c, CancellationToken ct) => c.Update(id, body, ct))
            .WithName("updateLearningCourse").RequirePermission(DevelopmentPermissionCodes.CatalogManage);

        g.MapPost("/courses/{id:guid}/archive", (Guid id, LearningCatalog c, CancellationToken ct) => c.SetArchived(id, true, ct))
            .WithName("archiveLearningCourse").RequirePermission(DevelopmentPermissionCodes.CatalogManage);

        g.MapPost("/courses/{id:guid}/restore", (Guid id, LearningCatalog c, CancellationToken ct) => c.SetArchived(id, false, ct))
            .WithName("restoreLearningCourse").RequirePermission(DevelopmentPermissionCodes.CatalogManage);

        // ---- Види обов'язкового навчання (зріз 3, ТЗ 8, БВ-9) ----
        var types = g.MapGroup("").RequireFeature(DevelopmentFeatureKeys.Events);
        types.MapGet("/training-types", (string? q, string? mandatory, string? periodicity, string? direction, string? cursor, int? limit, TrainingTypes t, CancellationToken ct) =>
                t.List(q, mandatory, periodicity, direction, cursor, limit, ct))
            .WithName("listTrainingTypes").RequirePermission(DevelopmentPermissionCodes.CatalogManage)
            .WithDescription("Активні курси каталогу з ознакою обов'язковості. mandatory: mandatory|optional; periodicity: periodic|once.");

        types.MapGet("/training-types/options", (TrainingTypes t, CancellationToken ct) => t.Options(ct))
            .WithName("getTrainingTypeOptions").RequirePermission(DevelopmentPermissionCodes.CatalogManage)
            .WithDescription("Значення правила охоплення з Org: посади, категорії персоналу, функції, підприємства.");

        types.MapGet("/courses/{id:guid}/mandatory", (Guid id, TrainingTypes t, CancellationToken ct) => t.Get(id, ct))
            .WithName("getTrainingType").RequirePermission(DevelopmentPermissionCodes.CatalogManage);

        types.MapPut("/courses/{id:guid}/mandatory", (Guid id, LearningTrainingTypeBody body, TrainingTypes t, CancellationToken ct) => t.Update(id, body, ct))
            .WithName("updateTrainingType").RequirePermission(DevelopmentPermissionCodes.CatalogManage)
            .WithDescription("Повна заміна: ознака, періодичність, тривалість і всі чотири списки охоплення беруться з тіла цілком; пропущений або порожній список означає «усі», пропущена періодичність — «одноразово», пропущена тривалість очищає значення. version — версія з GET (xmin): без неї перевірки на паралельну зміну немає, з застарілою — 409. Коди: course_not_found (404); course_archived, concurrency (409); periodicity_invalid, duration_invalid, coverage_too_many, coverage_invalid (422).");

        // ---- Аналітика керівника (зріз 3, ТЗ 8, БВ-22) ----
        types.MapGet("/team/mandatory", (Guid? departmentId, LearningViews v, CancellationToken ct) => v.TeamMandatory(departmentId, ct))
            .WithName("getTeamMandatoryTraining").RequirePermission(DevelopmentPermissionCodes.TeamRead)
            .WithDescription("Поточний рік у підрозділах області: потреба, пройшли, записані, строк сплив, ще не проходили — за видами, і до 10 найближчих заходів з кількістю своїх людей. Без ПІБ. Код: department_not_found (404).");

        // ---- Річна потреба (зріз 3, ТЗ 8, БВ-10) ----
        types.MapPost("/needs", async (LearningNeedBody body, AnnualNeed n, CancellationToken ct) =>
            {
                var calc = await n.Request(body, ct);
                return Results.Accepted($"/api/v1/development/needs/{calc.Id}", calc);
            })
            .WithName("requestNeedCalc").Produces<LearningNeedCalcDto>(StatusCodes.Status202Accepted).RequirePermission(DevelopmentPermissionCodes.EventsManage)
            .WithDescription("Ставить розрахунок річної потреби в чергу (джоба development-need підхоплює його за хвилину); статус опитується через GET /needs/{calcId}. Запит на ту саму пару «рік × вид», що вже чекає чи рахується, повертає наявний. Коди: year_invalid, course_not_mandatory (422); course_not_found (404).");

        types.MapGet("/needs", (int? year, AnnualNeed n, CancellationToken ct) => n.List(year, ct))
            .WithName("listNeedCalcs").RequireAnyPermission(DevelopmentPermissionCodes.EventsManage, DevelopmentPermissionCodes.EventsReport)
            .WithDescription("Розрахунки потреби (останні 30), за роком. Статуси: running, done, failed.");

        types.MapGet("/needs/{calcId:guid}", (Guid calcId, AnnualNeed n, CancellationToken ct) => n.Get(calcId, ct))
            .WithName("getNeedCalc").RequireAnyPermission(DevelopmentPermissionCodes.EventsManage, DevelopmentPermissionCodes.EventsReport)
            .WithDescription("Кількості за видом і підприємством. Область вужча за «все» — рядки лише за підрозділами області (partial = true, охоплені й чинні не повертаються). Без ПІБ. Код: need_calc_not_found (404).");

        types.MapGet("/needs/{calcId:guid}/people", (Guid calcId, Guid courseId, Guid? enterpriseId, string? cursor, int? limit, AnnualNeed n, CancellationToken ct) =>
                n.People(calcId, courseId, enterpriseId, cursor, limit, ct))
            .WithName("listNeedPeople").RequirePermission(DevelopmentPermissionCodes.EventsManage)
            .WithDescription("Поіменна розгортка потреби за видом (і підприємством): ПІБ, підрозділ, посада, строк і причина (never, expired, expiring). Лише в області користувача; кожен перегляд пишеться в журнал доступу.");

        // ---- Заходи й учасники (зріз 3, ТЗ 8, PR 3) ----
        const string SignedIn = "access.me.read";
        const string read = DevelopmentPermissionCodes.EventsRead, manage = DevelopmentPermissionCodes.EventsManage, fact = DevelopmentPermissionCodes.EventsFact;
        types.MapGet("/events", (DateOnly? from, DateOnly? to, Guid? courseId, string? status, TrainingEvents e, CancellationToken ct) => e.List(from, to, courseId, status, ct))
            .WithName("listTrainingEvents").RequirePermission(read)
            .WithDescription("Заходи, що перетинають період from…to (дати за Києвом; за замовчуванням −31…+120 днів, не довше 400). Область вужча за «все» — заходи без підприємства й підприємств області. До 500 (truncated). Код: range_invalid (422).");
        types.MapGet("/calendar", (DateOnly? from, DateOnly? to, Guid? courseId, TrainingEvents e, CancellationToken ct) => e.List(from, to, courseId, null, ct))
            .WithName("getTrainingCalendar").RequirePermission(read)
            .WithDescription("Календар заходів за період (те саме, що /events, без фільтра статусу).");
        types.MapGet("/events/{id:guid}", (Guid id, TrainingEvents e, CancellationToken ct) => e.Get(id, ct))
            .WithName("getTrainingEvent").RequirePermission(read).WithDescription("Код: event_not_found (404).");
        types.MapPost("/events", (LearningEventBody body, TrainingEvents e, CancellationToken ct) => e.Create(body, ct))
            .WithName("createTrainingEvent").RequirePermission(manage)
            .WithDescription("Коди: course_not_found (404); course_archived (409); dates_invalid, duration_invalid, capacity_invalid, responsible_not_found, enterprise_not_found, enterprise_required, title_too_long, location_too_long, link_too_long (422).");
        types.MapPut("/events/{id:guid}", (Guid id, LearningEventBody body, TrainingEvents e, CancellationToken ct) => e.Update(id, body, ct))
            .WithName("updateTrainingEvent").RequirePermission(manage)
            .WithDescription("Повна заміна полів запланованого заходу. Коди: event_not_found (404); event_closed, course_locked, dates_locked (є учасники — переносьте через /reschedule), concurrency (409); capacity_below_participants та коди створення (422).");
        types.MapPost("/events/{id:guid}/reschedule", (Guid id, LearningEventRescheduleBody body, TrainingEvents e, CancellationToken ct) => e.Reschedule(id, body, ct))
            .WithName("rescheduleTrainingEvent").RequirePermission(manage)
            .WithDescription("Перенести запланований захід: історія, rescheduleCount + 1, повідомлення учасникам і відповідальному, нагадування надсилаються заново. Коди: event_not_found (404); event_closed, concurrency (409); dates_invalid, duration_invalid, reschedule_in_past, reschedule_same_dates, reason_too_long (422).");
        types.MapPost("/events/{id:guid}/cancel", (Guid id, LearningEventCancelBody body, TrainingEvents e, CancellationToken ct) => e.Cancel(id, body, ct))
            .WithName("cancelTrainingEvent").RequirePermission(manage)
            .WithDescription("Скасувати запланований захід або той, що триває; причина обов'язкова й у повідомлення не йде. Коди: event_not_found (404); event_closed, concurrency (409); reason_required, reason_too_long (422).");
        types.MapGet("/events/{id:guid}/reschedules", (Guid id, TrainingEvents e, CancellationToken ct) => e.Reschedules(id, ct))
            .WithName("listTrainingEventReschedules").RequirePermission(read).WithDescription("Історія перенесень, від останнього. Код: event_not_found (404).");
        // Відповідальний за захід — будь-який користувач (без ролі навчання): лише вхід, чужий захід — 404.
        types.MapGet("/my-events", (MyTrainingEvents e, CancellationToken ct) => e.List(ct))
            .WithName("listMyTrainingEvents").RequirePermission(SignedIn)
            .WithDescription("Заходи, за які відповідає поточний користувач: незавершені й завершені за останні 60 днів.");
        types.MapGet("/my-events/{id:guid}", (Guid id, MyTrainingEvents e, CancellationToken ct) => e.Get(id, ct))
            .WithName("getMyTrainingEvent").RequirePermission(SignedIn)
            .WithDescription("Захід відповідального з усіма учасниками поіменно; hasAccount = false — людину треба попередити особисто. Перегляд — у журналі доступу. Код: event_not_found (404), зокрема для чужого заходу.");
        // Факт (PR 5): право залежить від заходу — відповідальний або керівник чи адміністратор, в області якого всі учасники; перевіряє сервіс.
        types.MapGet("/events/{id:guid}/fact", (Guid id, TrainingFacts f, CancellationToken ct) => f.Get(id, ct))
            .WithName("getTrainingEventFact").RequirePermission(SignedIn)
            .WithDescription("Форма факту: усі учасники поіменно з відмітками; editable = false — строк виправлення минув або захід скасовано. Перегляд — у журналі доступу. Коди: event_not_found (404), forbidden (403) — у заході є люди поза областю.");
        types.MapPut("/events/{id:guid}/fact", (Guid id, LearningEventFactBody body, TrainingFacts f, CancellationToken ct) => f.Record(id, body, ct))
            .WithName("recordTrainingEventFact").RequirePermission(SignedIn)
            .WithDescription("Внести або виправити факт (повна заміна): захід стає проведеним, присутнім записується проходження й закриваються призначення. Виправлення — до кінця місяця, наступного за фактичною датою. Коди: event_not_found, person_not_found (404); forbidden (403); event_closed, fact_locked, concurrency (409); date_in_future, date_too_early, duration_invalid, attended_required, not_participant, person_inactive, too_many_people (422).");
        types.MapDelete("/events/{id:guid}/fact", (Guid id, uint version, TrainingFacts f, CancellationToken ct) => f.Withdraw(id, version, ct))
            .WithName("withdrawTrainingEventFact").RequirePermission(SignedIn)
            .WithDescription("Вилучити помилково внесений факт: захід знову запланований або триває, його проходження вилучаються, закриті ними призначення відкриваються. Коди: event_not_found (404); forbidden (403); no_fact, fact_locked, concurrency (409).");
        types.MapGet("/events/{id:guid}/fact/people", (Guid id, string? q, TrainingFacts f, CancellationToken ct) => f.SearchPeople(id, q, ct))
            .WithName("searchTrainingFactPeople").RequirePermission(SignedIn)
            .WithDescription("Пошук незапланованого учасника за ПІБ (від 3 символів, до 20): відповідальному — підприємство заходу, керівнику й адміністратору — їхня область. Коди — як у GET /fact.");

        // ---- Оцінка навчання (БВ-3): автора оцінки не віддає жоден ендпоінт ----
        var ratings = types.MapGroup("").RequireFeature(DevelopmentFeatureKeys.Rating);
        ratings.MapGet("/me/ratings", (TrainingRatings r, CancellationToken ct) => r.Mine(ct))
            .WithName("listMyTrainingRatings").RequirePermission(DevelopmentPermissionCodes.LearningSelf)
            .WithDescription("Проведені заходи, де користувач був присутній і строк оцінювання ще не минув, з його власною оцінкою.");
        ratings.MapPut("/me/ratings/{eventId:guid}", (Guid eventId, LearningRatingBody body, TrainingRatings r, CancellationToken ct) => r.Rate(eventId, body, ct))
            .WithName("rateTrainingEvent").RequirePermission(DevelopmentPermissionCodes.LearningSelf)
            .WithDescription("Оцінити захід або змінити свою оцінку: 1…5 і коментар до 1000 символів. Коди: event_not_found (404) — не був присутній, захід не проведено чи користувач за нього відповідає; rating_closed (409); stars_invalid, comment_too_long (422).");
        ratings.MapGet("/ratings", (int? year, TrainingRatings r, CancellationToken ct) => r.Year(year, ct))
            .WithName("listTrainingRatings").RequirePermission(manage)
            .WithDescription("Оцінки за рік проведення за видами навчання й заходами області. average = null — оцінок замало. Код: year_invalid (422).");
        ratings.MapGet("/events/{id:guid}/rating", (Guid id, TrainingRatings r, CancellationToken ct) => r.Event(id, ct))
            .WithName("getTrainingEventRating").RequirePermission(manage)
            .WithDescription("Кількість оцінок заходу; від порога — середнє й коментарі без авторів і дат. Код: event_not_found (404).");

        // ---- Місцеві інструктажі (PR 5, БВ-18) ----
        const string briefing = DevelopmentPermissionCodes.BriefingRecord;
        types.MapGet("/briefings", (DateOnly? from, DateOnly? to, Guid? departmentId, string? cursor, int? limit, Briefings b, CancellationToken ct) => b.List(from, to, departmentId, cursor, limit, ct))
            .WithName("listBriefings").RequirePermission(briefing)
            .WithDescription("Інструктажі області за період (за замовчуванням — останні 92 дні), від останнього; без ПІБ. Коди: department_not_found (404); range_invalid (422).");
        types.MapPost("/briefings", (LearningBriefingBody body, Briefings b, CancellationToken ct) => b.Create(body, ct))
            .WithName("recordBriefing").RequirePermission(briefing)
            .WithDescription("Записати інструктаж: personIds — працівники області поіменно, outsideCount — лише люди, яких немає в системі (Q-294). Коди: department_not_found, person_not_found, course_not_found (404); briefing_duplicate (409); topic_required, topic_too_long, date_in_future, date_too_early, duration_invalid, participants_required, outside_count_invalid, too_many_people (422).");
        types.MapDelete("/briefings/{id:guid}", async (Guid id, Briefings b, CancellationToken ct) =>
            {
                await b.Delete(id, ct);
                return Results.NoContent();
            })
            .WithName("deleteBriefing").RequirePermission(briefing)
            .WithDescription("Вилучити помилковий запис у строк виправлення. Коди: briefing_not_found (404); briefing_locked (409).");
        types.MapGet("/briefings/{id:guid}/people", (Guid id, Briefings b, CancellationToken ct) => b.People(id, ct))
            .WithName("listBriefingPeople").RequirePermission(briefing)
            .WithDescription("Поіменні учасники з підрозділів області; кожен перегляд — у журналі доступу. Код: briefing_not_found (404).");
        types.MapGet("/briefings/options", (Briefings b, CancellationToken ct) => b.Options(ct))
            .WithName("getBriefingOptions").RequirePermission(briefing).WithDescription("Підрозділи області й обов'язкові види навчання для форми.");
        types.MapGet("/briefings/people", (Guid? departmentId, string? q, Briefings b, CancellationToken ct) => b.Candidates(departmentId, q, ct))
            .WithName("listBriefingCandidates").RequirePermission(briefing)
            .WithDescription("Люди для відмітки: підрозділ (без піддерева, до 200) або пошук за ПІБ в області (від 3 символів, до 20). Код: department_not_found (404).");

        // ---- Дашборд і місячний звіт (зріз 3, ТЗ 8, БВ-19, БВ-20): лише кількості, без ПІБ ----
        const string report = DevelopmentPermissionCodes.EventsReport;
        types.MapGet("/dashboard", (int? year, int? quarter, int? month, Guid? enterpriseId, string? function, string? category, Guid? courseId, TrainingDashboard d, CancellationToken ct) =>
                d.Get(new LearningDashboardFilter(year, quarter, month, enterpriseId, function, category, courseId), ct))
            .WithName("getTrainingDashboard").RequirePermission(report)
            .WithDescription("Потреба, заплановано, проведено, інструктажі за місяць, квартал або рік (типово — поточний рік) у межах області. Без ПІБ. Код: period_invalid (422).");
        types.MapGet("/reports/monthly", (MonthlyReports r, CancellationToken ct) => r.List(ct))
            .WithName("listMonthlyTrainingReports").RequirePermission(report)
            .WithDescription("Сформовані місячні звіти, від останнього. Область вужча за «все» — без підсумків і без завантаження.");
        types.MapGet("/reports/monthly/{month}/{version:int}/file", async (string month, int version, MonthlyReports r, CancellationToken ct) =>
            {
                var file = await r.File(month, version, ct);
                return Results.File(file.Content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", file.Name);
            })
            .WithName("downloadMonthlyTrainingReport").Produces<byte[]>(StatusCodes.Status200OK, "application/octet-stream").RequirePermission(report)
            .WithDescription("Файл xlsx про всю компанію: лише область «все», інакше 403. Завантаження — у журналі доступу. Код: report_not_found (404).");
        types.MapPost("/reports/monthly/{month}", (string month, MonthlyReports r, CancellationToken ct) => r.Regenerate(month, ct))
            .WithName("regenerateMonthlyTrainingReport").RequirePermission(manage)
            .WithDescription("Нова версія звіту за закритий місяць (yyyy-MM, до 24 місяців тому), без листів. Лише область «все». Код: month_invalid (422).");

        types.MapGet("/events/{id:guid}/participants", (Guid id, string? cursor, int? limit, TrainingEvents e, CancellationToken ct) => e.Participants(id, cursor, limit, ct))
            .WithName("listTrainingEventParticipants").RequirePermission(read)
            .WithDescription("Поіменно — лише учасники з підрозділів області; кожен перегляд пишеться в журнал доступу.");
        types.MapPost("/events/{id:guid}/participants", (Guid id, LearningEventParticipantsBody body, TrainingEvents e, CancellationToken ct) => e.AddParticipants(id, body, ct))
            .WithName("addTrainingEventParticipants").RequireAnyPermission(manage, fact)
            .WithDescription("Масовий запис: підрозділи з піддеревом (positionIds — фільтр), особи, fromNeed (лише events.manage). Керівник — лише люди свого піддерева (Q-293). Усе або нічого: capacity_exceeded (409, free, requested). Коди: event_not_found, department_not_found, person_not_found, need_calc_not_found (404); event_closed, need_not_ready (409); participants_required, too_many_people (422).");
        types.MapDelete("/events/{id:guid}/participants/{personId:guid}", async (Guid id, Guid personId, TrainingEvents e, CancellationToken ct) =>
            {
                await e.RemoveParticipant(id, personId, ct);
                return Results.NoContent();
            })
            .WithName("removeTrainingEventParticipant").RequireAnyPermission(manage, fact)
            .WithDescription("Лише учасник з підрозділу області запису. Коди: participant_not_found, event_not_found (404); event_closed (409).");
        types.MapGet("/events/{id:guid}/fill", (Guid id, TrainingEvents e, CancellationToken ct) => e.Fill(id, ct))
            .WithName("getTrainingEventFill").RequirePermission(read)
            .WithDescription("Наповнення за підрозділами області; учасники поза областю — otherCount без назв.");
        types.MapGet("/events/departments", (TrainingEvents e, CancellationToken ct) => e.Departments(ct))
            .WithName("listTrainingEventDepartments").RequireAnyPermission(manage, fact)
            .WithDescription("Підрозділи області запису (для вибору піддерева), впорядковані за шляхом.");
        types.MapGet("/events/people", (string? q, TrainingEvents e, CancellationToken ct) => e.SearchPeople(q, ct))
            .WithName("searchTrainingEventPeople").RequireAnyPermission(manage, fact)
            .WithDescription("Пошук працівників за ПІБ (від 3 символів, до 20) в області запису: відповідальний і окремі учасники.");

        // ---- Призначення ----
        g.MapGet("/assignments", (Guid? courseId, Guid? departmentId, string? status, string? kind, string? source, bool? overdue, string? cursor, int? limit,
                LearningAssignments a, CancellationToken ct) => a.List(new LearningAssignmentFilter(courseId, departmentId, status, kind, source, overdue), cursor, limit, ct))
            .WithName("listLearningAssignments").RequirePermission(DevelopmentPermissionCodes.AssignmentManage);

        g.MapGet("/completions/report", (DateOnly? from, DateOnly? to, Guid? departmentId, CompletionReport r, CancellationToken ct) => r.Get(from, to, departmentId, ct))
            .WithName("getLearningCompletionReport").RequirePermission(DevelopmentPermissionCodes.AssignmentManage)
            .WithDescription("Пройдене навчання за період (за замовчуванням — з початку року) за підприємством і напрямом. Коди: department_not_found (404); too_many_rows (409); range_invalid (422).");

        g.MapGet("/completions/export.xlsx", async (DateOnly? from, DateOnly? to, Guid? departmentId, CompletionReport r, CancellationToken ct) =>
            {
                var (content, name) = await r.Export(from, to, departmentId, ct);
                return Results.File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", name);
            })
            .WithName("exportLearningCompletions").Produces<byte[]>(StatusCodes.Status200OK, "application/octet-stream").RequirePermission(DevelopmentPermissionCodes.AssignmentManage)
            .WithDescription("Те саме поіменно, xlsx: працівник, підприємство, підрозділ, курс, напрям, дата, години. Вивантаження — у журналі доступу. Коди — як у звіті.");

        g.MapGet("/assignments/export.xlsx", async (Guid? courseId, Guid? departmentId, string? status, string? kind, string? source, bool? overdue, LearningAssignments a, CancellationToken ct) =>
            {
                var file = await a.Export(new LearningAssignmentFilter(courseId, departmentId, status, kind, source, overdue), ct);
                return Results.File(file.Content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", file.Name);
            })
            .WithName("exportLearningAssignments").Produces<byte[]>(StatusCodes.Status200OK, "application/octet-stream").RequirePermission(DevelopmentPermissionCodes.AssignmentManage);

        g.MapPost("/assignments", async (LearningAssignBody body, LearningAssignments a, CancellationToken ct) =>
            {
                var r = await a.Assign(body, ct);
                return r.Assignment is { } created
                    ? Results.Ok(created)
                    : Results.Json(new { code = "already_assigned", message = "Курс уже призначено працівнику.", assignmentId = r.ExistingId }, statusCode: StatusCodes.Status409Conflict);
            })
            .WithName("createLearningAssignment")
            .Produces<LearningAssignmentDto>(StatusCodes.Status200OK)
            .RequirePermission(DevelopmentPermissionCodes.AssignmentManage);

        // Довідник посад для масового призначення за посадами: адміністратору навчання не потрібен дозвіл штатного розкладу Org.
        g.MapGet("/positions", ([FromQuery(Name = "departmentId")] Guid[]? departmentIds, LearningAssignments a, CancellationToken ct) => a.Positions(departmentIds, ct))
            .WithName("listLearningPositions").RequirePermission(DevelopmentPermissionCodes.AssignmentManage);

        g.MapPost("/assignments/bulk/preview", (LearningBulkBody body, LearningAssignments a, CancellationToken ct) => a.BulkPreview(body, ct))
            .WithName("previewLearningBulk").RequirePermission(DevelopmentPermissionCodes.AssignmentManage);

        g.MapPost("/assignments/bulk", (LearningBulkBody body, LearningAssignments a, CancellationToken ct) => a.Bulk(body, ct))
            .WithName("createLearningBulk").RequirePermission(DevelopmentPermissionCodes.AssignmentManage);

        g.MapPost("/assignments/{id:guid}/cancel", (Guid id, LearningCancelBody? body, LearningAssignments a, CancellationToken ct) => a.Cancel(id, body, ct))
            .WithName("cancelLearningAssignment").RequirePermission(DevelopmentPermissionCodes.AssignmentManage);

        g.MapPost("/assignments/{id:guid}/complete", (Guid id, LearningCompleteBody body, LearningAssignments a, CancellationToken ct) => a.Complete(id, body, ct))
            .WithName("completeLearningAssignment").RequirePermission(DevelopmentPermissionCodes.AssignmentManage);

        g.MapPut("/assignments/{id:guid}/due", (Guid id, LearningDueBody body, LearningAssignments a, CancellationToken ct) => a.SetDue(id, body, ct))
            .WithName("setLearningAssignmentDue").RequirePermission(DevelopmentPermissionCodes.AssignmentManage);

        g.MapPost("/completions", (LearningCompletionBody body, LearningAssignments a, CancellationToken ct) => a.Record(body, ct))
            .WithName("recordLearningCompletion").RequirePermission(DevelopmentPermissionCodes.CompletionRecord);

        // ---- Запити HR на навчання ----
        var requests = g.MapGroup("/requests").RequireFeature(DevelopmentFeatureKeys.HrRequests);
        requests.MapGet("/", (string? status, LearningRequests r, CancellationToken ct) => r.List(status, ct))
            .WithName("listLearningRequests").RequirePermission(DevelopmentPermissionCodes.RequestHandle);
        requests.MapGet("/{id:guid}", (Guid id, LearningRequests r, CancellationToken ct) => r.Get(id, ct))
            .WithName("getLearningRequest").RequirePermission(DevelopmentPermissionCodes.RequestHandle);
        requests.MapPost("/{id:guid}/assign", (Guid id, LearningRequestAssignBody body, LearningRequests r, CancellationToken ct) => r.Assign(id, body, ct))
            .WithName("assignLearningRequest").RequirePermission(DevelopmentPermissionCodes.RequestHandle);
        requests.MapPost("/{id:guid}/return", (Guid id, LearningRequests r, CancellationToken ct) => r.Return(id, ct))
            .WithName("returnLearningRequest").RequirePermission(DevelopmentPermissionCodes.RequestHandle);

        MapProgramsAndRules(g);
        MapReserve(g);
        MapPlans(g);
        g.MapAssessments();

        // ---- LMS ----
        var lms = g.MapGroup("/lms");
        lms.MapPost("/import", async (IFormFile? file, string? dataset, bool? dryRun, bool? confirmArchive, LmsAdmin admin, CancellationToken ct) =>
            {
                if (file is null || file.Length == 0) throw new AppException("lms_import_no_file", "Додайте файл у полі «file».", 400);
                if (file.Length > LmsAdmin.MaxImportBytes) throw new AppException("lms_import_too_large", "Файл більший за 10 МБ.", 400);
                await using var stream = file.OpenReadStream();
                var report = await admin.Import(stream, file.FileName, dataset, dryRun == true, confirmArchive == true, ct);
                // Масове архівування без підтвердження нічого не змінило: 409 зі звітом.
                return report.ConfirmationRequired && confirmArchive != true && dryRun != true
                    ? Results.Json(report, statusCode: StatusCodes.Status409Conflict)
                    : Results.Ok(report);
            })
            .WithName("importLms")
            .WithMetadata(new RequestSizeLimitAttribute(MaxUpload), new RequestFormLimitsAttribute { MultipartBodyLengthLimit = MaxUpload })
            .DisableAntiforgery()
            .Accepts<IFormFile>("multipart/form-data")
            .Produces<LearningImportReportDto>(StatusCodes.Status200OK)
            .Produces<LearningImportReportDto>(StatusCodes.Status409Conflict)
            .RequirePermission(DevelopmentPermissionCodes.LmsImport);

        lms.MapPost("/pull", async (bool? confirmArchive, LmsAdmin admin, CancellationToken ct) =>
            {
                var report = await admin.PullNow(confirmArchive == true, ct);
                return report.ConfirmationRequired && confirmArchive != true ? Results.Json(report, statusCode: StatusCodes.Status409Conflict) : Results.Ok(report);
            })
            .WithName("pullLms")
            .Produces<LearningImportReportDto>(StatusCodes.Status200OK)
            .Produces<LearningImportReportDto>(StatusCodes.Status409Conflict)
            .RequirePermission(DevelopmentPermissionCodes.LmsImport);

        lms.MapGet("/pending-enrolments", (string? kind, string? cursor, int? limit, LmsAdmin admin, CancellationToken ct) => admin.Pending(kind, cursor, limit, ct))
            .WithName("listLmsPendingEnrolments").RequirePermission(DevelopmentPermissionCodes.LmsImport);

        lms.MapGet("/pending-enrolments.xlsx", async (string? kind, LmsAdmin admin, HttpContext http, CancellationToken ct) =>
            {
                var file = await admin.PendingExport(kind, ct);
                // Id обміну вивантаження: «Внесено в LMS» з exchangeId позначає лише рядки цього файлу.
                http.Response.Headers["X-Lms-Exchange-Id"] = file.ExchangeId.ToString();
                return Results.File(file.Content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", file.Name);
            })
            .WithName("exportLmsPendingEnrolments").Produces<byte[]>(StatusCodes.Status200OK, "application/octet-stream").RequirePermission(DevelopmentPermissionCodes.LmsImport);

        lms.MapPost("/enrolments/mark-done", async (LearningMarkDoneBody body, LmsAdmin admin, CancellationToken ct) => new { marked = await admin.MarkDone(body, ct) })
            .WithName("markLmsEnrolmentsDone").RequirePermission(DevelopmentPermissionCodes.LmsImport);

        lms.MapGet("/status", (LmsAdmin admin, CancellationToken ct) => admin.Status(ct))
            .WithName("getLmsStatus").RequirePermission(DevelopmentPermissionCodes.LmsImport);

        lms.MapGet("/exchanges", (string? cursor, LmsAdmin admin, CancellationToken ct) => admin.Exchanges(cursor, ct))
            .WithName("listLmsExchanges").RequirePermission(DevelopmentPermissionCodes.LmsImport);
    }

    /// <summary>Зріз 2, PR 1 (тогл <c>development.rules</c>): програми, записи, правила, проходи виявлення тригерів.</summary>
    private static void MapProgramsAndRules(RouteGroupBuilder g)
    {
        const string Codes404 = "Чужа область і відсутній об'єкт — однаковий 404.";

        // ---- Програми ----
        var programs = g.MapGroup("/programs").RequireFeature(DevelopmentFeatureKeys.Rules);
        programs.MapGet("/", (string? q, string? status, string? cursor, LearningPrograms p, CancellationToken ct) => p.List(q, status, cursor, ct))
            .WithName("listLearningPrograms").WithDescription("Програми: status — active (за замовчуванням), archived або all; пошук за назвою.")
            .RequirePermission(DevelopmentPermissionCodes.CatalogRead);
        programs.MapGet("/{id:guid}", (Guid id, LearningPrograms p, CancellationToken ct) => p.Get(id, ct))
            .WithName("getLearningProgram").WithDescription("Коди: program_not_found (404).").RequirePermission(DevelopmentPermissionCodes.CatalogRead);
        programs.MapPost("/", (LearningProgramBody body, LearningPrograms p, CancellationToken ct) => p.Create(body, ct))
            .WithName("createLearningProgram")
            .WithDescription("До 30 курсів каталогу з видом і строком (днів від старту). Коди: program_title_invalid, program_courses_invalid, due_days_invalid (422).")
            .RequirePermission(DevelopmentPermissionCodes.ProgramManage)
            .WithIdempotency(required: false);
        programs.MapPut("/{id:guid}", (Guid id, LearningProgramBody body, LearningPrograms p, CancellationToken ct) => p.Update(id, body, ct))
            .WithName("updateLearningProgram")
            .WithDescription("Зміна назви й складу діє лише на нові записи. Коди: program_not_found (404), program_title_invalid, program_courses_invalid, due_days_invalid (422), concurrency (409).")
            .RequirePermission(DevelopmentPermissionCodes.ProgramManage);
        programs.MapPost("/{id:guid}/archive", (Guid id, LearningPrograms p, CancellationToken ct) => p.SetArchived(id, true, ct))
            .WithName("archiveLearningProgram").RequirePermission(DevelopmentPermissionCodes.ProgramManage);
        programs.MapPost("/{id:guid}/restore", (Guid id, LearningPrograms p, CancellationToken ct) => p.SetArchived(id, false, ct))
            .WithName("restoreLearningProgram").RequirePermission(DevelopmentPermissionCodes.ProgramManage);
        programs.MapPost("/{id:guid}/enrolments", (Guid id, LearningProgramEnrolBody body, LearningPrograms p, CancellationToken ct) => p.Enrol(id, body, ct))
            .WithName("enrolLearningProgram")
            .WithDescription("До 100 осіб; область — підрозділ кожної особи (чужа — 404 person_not_found на весь запит). Курс, уже активно призначений, не дублюється. " +
                             "Коди: program_not_found, person_not_found (404); people_required, people_too_many, program_courses_invalid, started_on_invalid (422); " +
                             "program_archived, program_already_enrolled (409, з enrolmentId — коли запит на одну особу, уже записану).")
            .RequirePermission(DevelopmentPermissionCodes.AssignmentManage)
            .WithIdempotency(required: false);

        var enrolments = g.MapGroup("/program-enrolments").RequireFeature(DevelopmentFeatureKeys.Rules);
        enrolments.MapGet("/", (Guid? programId, Guid? departmentId, string? status, string? cursor, LearningPrograms p, CancellationToken ct) =>
                p.Enrolments(programId, departmentId, status, cursor, ct))
            .WithName("listLearningProgramEnrolments").WithDescription("Записи області. Коди: department_not_found (404).")
            .RequirePermission(DevelopmentPermissionCodes.AssignmentManage);
        enrolments.MapPost("/{id:guid}/cancel", (Guid id, LearningVersionBody? body, LearningPrograms p, CancellationToken ct) => p.Cancel(id, body, ct))
            .WithName("cancelLearningProgramEnrolment")
            .WithDescription("Скасовує незавершені призначення запису (program_cancelled). Коди: program_not_found (404), enrolment_status_invalid, concurrency (409).")
            .RequirePermission(DevelopmentPermissionCodes.AssignmentManage);

        // ---- Правила ----
        var rules = g.MapGroup("/rules").RequireFeature(DevelopmentFeatureKeys.Rules);
        rules.MapGet("/", (string? trigger, string? status, string? cursor, LearningRules r, CancellationToken ct) => r.List(trigger, status, cursor, ct))
            .WithName("listLearningRules").WithDescription("Правила, чий фільтр підрозділів у області (порожній фільтр — лише область «все»); status за замовчуванням — усі, крім archived.")
            .RequirePermission(DevelopmentPermissionCodes.RuleManage);
        rules.MapGet("/{id:guid}", (Guid id, LearningRules r, CancellationToken ct) => r.Get(id, ct))
            .WithName("getLearningRule").WithDescription("Коди: rule_not_found (404). " + Codes404).RequirePermission(DevelopmentPermissionCodes.RuleManage);
        rules.MapPost("/", (LearningRuleBody body, LearningRules r, CancellationToken ct) => r.Create(body, ct))
            .WithName("createLearningRule")
            .WithDescription("Нове правило в статусі draft. Тригери reserve і mentor нічого не призначають: правило дає пропозицію координатору (listReserveProposals). Коди: department_not_found (404); rule_title_invalid, rule_trigger_invalid, rule_target_invalid, " +
                             "rule_filter_invalid, due_days_invalid (422).")
            .RequirePermission(DevelopmentPermissionCodes.RuleManage)
            .WithIdempotency(required: false);
        rules.MapPut("/{id:guid}", (Guid id, LearningRuleBody body, LearningRules r, CancellationToken ct) => r.Update(id, body, ct))
            .WithName("updateLearningRule")
            .WithDescription("Коди: rule_not_found, department_not_found (404); rule_locked (тригер чи ціль після першої активації), rule_status_invalid (архів), " +
                             "rule_trigger_invalid, rule_target_invalid, rule_filter_invalid (422); concurrency (409).")
            .RequirePermission(DevelopmentPermissionCodes.RuleManage);
        rules.MapPost("/{id:guid}/activate", (Guid id, LearningVersionBody? body, LearningRules r, CancellationToken ct) => r.Move(id, RuleStatuses.Active, body, ct))
            .WithName("activateLearningRule").WithDescription("Правило діє на події, виявлені після активації. Коди: rule_not_found (404), rule_status_invalid, rule_target_invalid (422).")
            .RequirePermission(DevelopmentPermissionCodes.RuleManage);
        rules.MapPost("/{id:guid}/pause", (Guid id, LearningVersionBody? body, LearningRules r, CancellationToken ct) => r.Move(id, RuleStatuses.Paused, body, ct))
            .WithName("pauseLearningRule").WithDescription("Події, оброблені під час паузи, для правила втрачені. Коди: rule_not_found (404), rule_status_invalid (422).")
            .RequirePermission(DevelopmentPermissionCodes.RuleManage);
        rules.MapPost("/{id:guid}/archive", (Guid id, LearningVersionBody? body, LearningRules r, CancellationToken ct) => r.Move(id, RuleStatuses.Archived, body, ct))
            .WithName("archiveLearningRule").WithDescription("Створених призначень не скасовує. Коди: rule_not_found (404), rule_status_invalid (422).")
            .RequirePermission(DevelopmentPermissionCodes.RuleManage);
        rules.MapGet("/{id:guid}/applications", (Guid id, string? outcome, string? cursor, LearningRules r, CancellationToken ct) => r.Applications(id, outcome, cursor, ct))
            .WithName("listLearningRuleApplications").WithDescription("Коди: rule_not_found (404).").RequirePermission(DevelopmentPermissionCodes.RuleManage);

        // ---- Проходи виявлення (область «все», інакше 403) ----
        var runs = g.MapGroup("/trigger-runs").RequireFeature(DevelopmentFeatureKeys.Rules);
        runs.MapGet("/", (string? status, string? cursor, LearningRules r, CancellationToken ct) => r.Runs(status, cursor, ct))
            .WithName("listLearningTriggerRuns").WithDescription("Лише область «все» (інакше 403). awaitingDecision — прохід чекає confirm/discard.").RequirePermission(DevelopmentPermissionCodes.RuleManage);
        runs.MapGet("/{id:guid}/events", (Guid id, string? trigger, string? cursor, LearningRules r, CancellationToken ct) => r.Events(id, trigger, cursor, ct))
            .WithName("listLearningTriggerRunEvents").WithDescription("Лише область «все» (інакше 403). Коди: trigger_run_not_found (404).")
            .RequirePermission(DevelopmentPermissionCodes.RuleManage);
        runs.MapPost("/{id:guid}/confirm", (Guid id, LearningVersionBody? body, LearningRules r, CancellationToken ct) => r.Decide(id, true, body, ct))
            .WithName("confirmLearningTriggerRun")
            .WithDescription("Прохід, що чекає рішення (awaitingDecision: held або failed з необробленими переведеннями чи керівниками): переведення й керівників застосує development-sync з повторною перевіркою. Коди: trigger_run_not_found (404), trigger_run_decided, concurrency (409).")
            .RequirePermission(DevelopmentPermissionCodes.RuleManage);
        runs.MapPost("/{id:guid}/discard", (Guid id, LearningVersionBody? body, LearningRules r, CancellationToken ct) => r.Decide(id, false, body, ct))
            .WithName("discardLearningTriggerRun")
            .WithDescription("Прохід, що чекає рішення (awaitingDecision: held або failed з необробленими переведеннями чи керівниками): переведення й керівники проходу оброблені без застосувань (прийоми — ні). Коди: trigger_run_not_found (404), trigger_run_decided, concurrency (409).")
            .RequirePermission(DevelopmentPermissionCodes.RuleManage);
    }

    /// <summary>
    /// Перед фільтром ідемпотентності змін резерву: лише коли сховище (ADR-0019) уже має завершену відповідь на (виконавець, <c>Idempotency-Key</c>) цієї
    /// операції — видимість (404, як у першого запиту) і журнал доступу до повтору збереженої відповіді. Перший запит із ключем перевіряє й журналює обробник.
    /// </summary>
    private static TBuilder CheckReserveBeforeReplay<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder
    {
        builder.AddEndpointFilter(async (ctx, next) =>
        {
            var http = ctx.HttpContext;
            var header = http.Request.Headers[IdempotencyEndpointExtensions.HeaderName];
            if (header.Count == 1
                && IdempotencyActor.Of(http.RequestServices.GetRequiredService<ICurrentActor>()) is { } actor
                && http.GetEndpoint()?.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName is { } operation
                && await http.RequestServices.GetRequiredService<IIdempotencyStore>().FindCompleted(actor, header.ToString(), operation, http.RequestAborted) is { } stored)
            {
                Guid? id = Guid.TryParse(Convert.ToString(http.Request.RouteValues["id"], System.Globalization.CultureInfo.InvariantCulture), out var g) ? g : null;
                var body = ctx.Arguments.FirstOrDefault(a => a is ReserveKeyPositionBody or ReserveNominationBody);
                await http.RequestServices.GetRequiredService<LearningReserve>().EnsureVisibleBeforeReplay(operation, id, body, stored, http.RequestAborted);
            }
            return await next(ctx);
        });
        return builder;
    }

    /// <summary>
    /// Зріз 2, PR 2 (тогл <c>development.reserve</c>): кадровий резерв. Себе й наступників своєї посади не бачить ніхто; без зв'язку з особою читання за
    /// <c>reserve.read</c> порожнє; читання наступників — з журналом доступу до відповіді (збій — 503 access_log_unavailable).
    /// </summary>
    private static void MapReserve(RouteGroupBuilder g)
    {
        const string Hidden = "Чужа область, власна номінація, посада, яку обіймає користувач (зокрема сумісництво чи майбутні відносини) або на яку він сам номінований, " +
                              "і відсутній об'єкт — однаковий 404, і для читання, і для змін.";
        const string Replay = " Повтор з тим самим Idempotency-Key знову перевіряє видимість (404) і пише журнал доступу (503 access_log_unavailable).";
        var r = g.MapGroup("/reserve").RequireFeature(DevelopmentFeatureKeys.Reserve);
        string[] read = [DevelopmentPermissionCodes.ReserveRead, DevelopmentPermissionCodes.ReserveManage];

        r.MapGet("/summary", (Guid? departmentId, LearningReserve s, CancellationToken ct) => s.Summary(departmentId, ct))
            .WithName("getReserveSummary")
            .WithDescription("Лічильники резерву області (без своїх посад і себе). Без зв'язку з особою для reserve.read — нулі. Коди: department_not_found (404).")
            .RequireAnyPermission(read);
        r.MapGet("/key-positions", (Guid? departmentId, string? coverage, string? cursor, LearningReserve s, CancellationToken ct) => s.KeyPositions(departmentId, coverage, cursor, ct))
            .WithName("listReserveKeyPositions")
            .WithDescription("Активні ключові посади області без тих, які обіймає користувач; coverage — none, not_ready, ready. Коди: department_not_found (404), validation (422).")
            .RequireAnyPermission(read);
        r.MapGet("/key-positions/{id:guid}", (Guid id, LearningReserve s, CancellationToken ct) => s.KeyPosition(id, ct))
            .WithName("getReserveKeyPosition")
            .WithDescription("Картка з наступниками (рядок журналу доступу reserve_list до відповіді). Коди: key_position_not_found (404), access_log_unavailable (503). " + Hidden)
            .RequireAnyPermission(read);
        r.MapPost("/key-positions", (ReserveKeyPositionBody body, LearningReserve s, CancellationToken ct) => s.CreateKeyPosition(body, ct))
            .WithName("createReserveKeyPosition")
            .WithDescription("Посада має штатну одиницю в підрозділі. Коди: department_not_found (404); key_position_invalid (422, зокрема посада, яку обіймає автор); " +
                             "key_position_exists (409, з keyPositionId; без нього — посада, прихована від користувача)." + Replay)
            .RequirePermission(DevelopmentPermissionCodes.ReserveManage)
            .CheckReserveBeforeReplay()
            .WithIdempotency(required: false);
        r.MapPost("/key-positions/{id:guid}/archive", (Guid id, LearningVersionBody? body, LearningReserve s, CancellationToken ct) => s.ArchiveKeyPosition(id, body, ct))
            .WithName("archiveReserveKeyPosition")
            .WithDescription("Активні номінації закриваються (key_position_archived). Коди: key_position_not_found (404), key_position_invalid (422, уже в архіві), concurrency (409). " + Hidden)
            .RequirePermission(DevelopmentPermissionCodes.ReserveManage);

        r.MapGet("/nominations", (Guid? departmentId, string? readiness, bool? reviewDue, string? cursor, LearningReserve s, CancellationToken ct) =>
                s.Nominations(departmentId, readiness, reviewDue, cursor, ct))
            .WithName("listReserveNominations")
            .WithDescription("Активні номінації: для reserve.manage — ключова посада в області; для reserve.read — резервіст або ключова посада в області (лише зі зв'язком з особою). " +
                             "Без обґрунтування й переглядів. reviewDue — перегляд протягом review-notice-days. Рядки сторінки — у журнал доступу (reserve_list). " +
                             "Коди: department_not_found (404), readiness_invalid (422), access_log_unavailable (503).")
            .RequireAnyPermission(read);
        r.MapGet("/nominations/{id:guid}", (Guid id, LearningReserve s, CancellationToken ct) => s.Nomination(id, ct))
            .WithName("getReserveNomination")
            .WithDescription("Картка (рядок журналу доступу reserve_view до відповіді). justification, closeComment, reviews, mentor — лише для reserve.manage. " +
                             "Коди: nomination_not_found (404), access_log_unavailable (503). " + Hidden)
            .RequireAnyPermission(read);
        r.MapPost("/nominations", (ReserveNominationBody body, LearningReserve s, CancellationToken ct) => s.Nominate(body, ct))
            .WithName("createReserveNomination")
            .WithDescription("Без подій і повідомлень. Коди: key_position_not_found, person_not_found (404); reserve_person_invalid, reserve_mentor_invalid, readiness_invalid, " +
                             "justification_required, reserve_successors_limit (422); nomination_exists (409, з nominationId), concurrency (409)." + " Рядок reserve_view — до збереження: access_log_unavailable (503) — нічого не збережено. " + Hidden + Replay)
            .RequirePermission(DevelopmentPermissionCodes.ReserveManage)
            .CheckReserveBeforeReplay()
            .WithIdempotency(required: false);
        r.MapPut("/nominations/{id:guid}/mentor", (Guid id, ReserveMentorBody body, LearningReserve s, CancellationToken ct) => s.SetMentor(id, body, ct))
            .WithName("setReserveNominationMentor")
            .WithDescription("Наставник — запис для HR: йому нічого не надсилається. mentorPersonId null — прибрати; version обов'язкова. Рядок reserve_view — до збереження. " +
                             "Коди: nomination_not_found (404), reserve_mentor_invalid, version_required (422), nomination_closed, concurrency (409), access_log_unavailable (503, нічого не збережено). " + Hidden)
            .RequirePermission(DevelopmentPermissionCodes.ReserveManage);
        r.MapPost("/nominations/{id:guid}/reviews", (Guid id, ReserveReviewBody body, LearningReserve s, CancellationToken ct) => s.Review(id, body, ct))
            .WithName("reviewReserveNomination")
            .WithDescription("Нова готовність, коментар (шифр), наступний перегляд (за замовчуванням +review-months); version обов'язкова. Рядок reserve_view — до збереження. " +
                             "Коди: nomination_not_found (404); readiness_invalid, comment_invalid, next_review_invalid, version_required (422); nomination_closed, concurrency (409); " +
                             "access_log_unavailable (503, нічого не збережено). " + Hidden + Replay)
            .RequirePermission(DevelopmentPermissionCodes.ReserveManage)
            .CheckReserveBeforeReplay()
            .WithIdempotency(required: false);
        r.MapPost("/nominations/{id:guid}/close", (Guid id, ReserveCloseBody? body, LearningReserve s, CancellationToken ct) => s.Close(id, body, ct))
            .WithName("closeReserveNomination")
            .WithDescription("Закриття вручну (by_hr), коментар необов'язковий (шифр). Рядок reserve_view — до збереження. Коди: nomination_not_found (404), comment_invalid (422), " +
                             "nomination_closed, concurrency (409), access_log_unavailable (503, нічого не збережено). " + Hidden)
            .RequirePermission(DevelopmentPermissionCodes.ReserveManage);

        // Пропозиції навчання за правилами reserve і mentor: додатково потрібне право призначати навчання цій людині (перевіряє сервіс).
        var p = r.MapGroup("/proposals").RequireFeature(DevelopmentFeatureKeys.Rules).RequireFeature(DevelopmentFeatureKeys.ReserveProposals);
        p.MapGet("/", (ReserveProposals s, CancellationToken ct) => s.List(ct))
            .WithName("listReserveProposals")
            .WithDescription("Кому варто призначити навчання за правилами reserve і mentor: номінація у веденні користувача й людина в області development.assignment.manage; без цього права — " +
                             "порожньо. Без пропозицій про самого користувача. До 200 рядків, total — усі. Рядки — у журнал доступу (reserve_list). Коди: access_log_unavailable (503).")
            .RequirePermission(DevelopmentPermissionCodes.ReserveManage);
        p.MapPost("/accept", (ReserveProposalBody body, ReserveProposals s, CancellationToken ct) => s.Decide(body, ReserveProposalDecisions.Accepted, ct))
            .WithName("acceptReserveProposal")
            .WithDescription("Звичайне ручне призначення курсу чи запис на програму зі звичайним повідомленням людині; ні правила, ні резерву в призначенні не видно. " +
                             "Коди: nomination_not_found (404), proposal_decided (409, вже вирішено або неактуально), access_log_unavailable (503). " + Hidden)
            .RequirePermission(DevelopmentPermissionCodes.ReserveManage);
        p.MapPost("/dismiss", (ReserveProposalBody body, ReserveProposals s, CancellationToken ct) => s.Decide(body, ReserveProposalDecisions.Dismissed, ct))
            .WithName("dismissReserveProposal")
            .WithDescription("Прибрати пропозицію без призначення. Коди: nomination_not_found (404), proposal_decided (409), access_log_unavailable (503). " + Hidden)
            .RequirePermission(DevelopmentPermissionCodes.ReserveManage);
    }

    /// <summary>Перед фільтром ідемпотентності ІПР: лише для збереженої завершеної відповіді — видимість плану (404) і журнал доступу до повтору.</summary>
    private static TBuilder CheckPlanBeforeReplay<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder
    {
        builder.AddEndpointFilter(async (ctx, next) =>
        {
            var http = ctx.HttpContext;
            var header = http.Request.Headers[IdempotencyEndpointExtensions.HeaderName];
            if (header.Count == 1
                && IdempotencyActor.Of(http.RequestServices.GetRequiredService<ICurrentActor>()) is { } actor
                && http.GetEndpoint()?.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName is { } operation
                && await http.RequestServices.GetRequiredService<IIdempotencyStore>().FindCompleted(actor, header.ToString(), operation, http.RequestAborted) is { } stored)
            {
                Guid? id = Guid.TryParse(Convert.ToString(http.Request.RouteValues["id"], System.Globalization.CultureInfo.InvariantCulture), out var g) ? g : null;
                var plans = http.RequestServices.GetRequiredService<LearningPlans>();
                var rerender = await plans.EnsureVisibleBeforeReplay(operation, id, stored, http.RequestAborted);
                var result = await next(ctx);
                // Повтор (фільтр ідемпотентності повернув збережену відповідь, ще не записану): замість збереженої картки — поточна, бо збережена могла
                // містити nominationId, якого глядач уже не бачить. Нове виконання фільтр записує сам і повертає EmptyHttpResult.
                if (rerender is { } pid && result is IResult and not Microsoft.AspNetCore.Http.HttpResults.EmptyHttpResult)
                {
                    var card = await plans.ReplayCard(pid, http.RequestAborted);
                    http.Response.Headers[IdempotencyEndpointExtensions.ReplayedHeader] = "true";
                    return Results.Json(card);
                }
                return result;
            }
            return await next(ctx);
        });
        return builder;
    }

    /// <summary>
    /// Зріз 2, PR 3 (тогл <c>development.idp</c>): ІПР. Власного плану не бачить і не веде ніхто; без зв'язку з особою список, картки й зміни — за областю права
    /// (себе — за підтвердженим робочим email, Q-311), створення — 422 person_link_required; картка й відповіді змін — з журналом доступу idp_view (збій — 503, у змінах нічого не збережено).
    /// </summary>
    private static void MapPlans(RouteGroupBuilder g)
    {
        const string Hidden = "Чужа область, власний план і відсутній план — однаковий 404 idp_not_found.";
        const string Logged = " Рядок idp_view — до збереження: access_log_unavailable (503) — нічого не збережено.";
        const string Replay = " Повтор з тим самим Idempotency-Key знову перевіряє видимість (404) і пише журнал доступу (503 access_log_unavailable).";
        const string Manage = DevelopmentPermissionCodes.IdpManage;
        var p = g.MapGroup("/idps").RequireFeature(DevelopmentFeatureKeys.Idp);

        p.MapGet("/", (Guid? departmentId, string? status, bool? reviewDue, string? cursor, LearningPlans s, CancellationToken ct) => s.List(departmentId, status, reviewDue, cursor, ct))
            .WithName("listDevelopmentPlans")
            .WithDescription("ІПР області без власного; status — draft, active, closed, cancelled, open (за замовчуванням: draft і active) або all; reviewDue — активні з переглядом " +
                             "протягом review-notice-days. Без текстів цілей і дій. Без зв'язку з особою — уся область права, крім плану особи з тим самим підтвердженим email. Коди: department_not_found (404), validation (422).")
            .RequirePermission(Manage);
        p.MapGet("/{id:guid}", (Guid id, LearningPlans s, CancellationToken ct) => s.Get(id, ct))
            .WithName("getDevelopmentPlan")
            .WithDescription("Картка з цілями, діями й переглядами (рядок журналу доступу idp_view до відповіді). nominationId — лише якщо користувач сам бачить номінацію в резерві. " +
                             "warnings: idp_text_mentions_reserve. Коди: idp_not_found (404), access_log_unavailable (503). " + Hidden)
            .RequirePermission(Manage);
        p.MapPost("/", (DevelopmentPlanBody body, LearningPlans s, CancellationToken ct) => s.Create(body, ct))
            .WithName("createDevelopmentPlan")
            .WithDescription("Чернетка плану для працівника області (не для себе). Коди: person_not_found, nomination_not_found (404); person_link_required, idp_self_forbidden, " +
                             "idp_title_invalid, idp_period_invalid (422); idp_already_open (409, з idpId)." + Logged + Replay)
            .RequirePermission(Manage)
            .CheckPlanBeforeReplay()
            .WithIdempotency(required: false);
        p.MapPut("/{id:guid}", (Guid id, DevelopmentPlanUpdateBody body, LearningPlans s, CancellationToken ct) => s.Update(id, body, ct))
            .WithName("updateDevelopmentPlan")
            .WithDescription("Уся структура одним PUT, version обов'язкова. Елемент без id створюється; відсутній — у чернетці видаляється, в активному плані стає dropped. " +
                             "Зміна змісту активного плану скидає ознайомлення працівника. Коди: idp_not_found (404); version_required, idp_title_invalid, idp_period_invalid, " +
                             "idp_too_many_goals, idp_too_many_actions, idp_goal_invalid, idp_action_invalid (422); idp_status_invalid, concurrency (409)." + Logged + " " + Hidden)
            .RequirePermission(Manage);
        p.MapPost("/{id:guid}/activate", (Guid id, LearningVersionBody? body, LearningPlans s, CancellationToken ct) => s.Activate(id, body, ct))
            .WithName("activateDevelopmentPlan")
            .WithDescription("Чернетка → активний: дії курсу й програми стають призначеннями й записами, працівнику — повідомлення. Коди: idp_not_found, person_not_found (404); " +
                             "idp_empty, idp_action_invalid (422); idp_status_invalid, concurrency (409)." + Logged + " " + Hidden)
            .RequirePermission(Manage);
        p.MapPost("/{id:guid}/cancel", (Guid id, DevelopmentPlanCommentBody? body, LearningPlans s, CancellationToken ct) => s.Cancel(id, body, ct))
            .WithName("cancelDevelopmentPlan")
            .WithDescription("Скасування чернетки або активного плану з коментарем; незавершене навчання, створене планом, скасовується. version обов'язкова. " +
                             "Коди: idp_not_found (404); version_required, comment_required, comment_invalid (422); idp_status_invalid, concurrency (409)." + Logged + " " + Hidden)
            .RequirePermission(Manage);
        p.MapPost("/{id:guid}/actions/{actionId:guid}/complete", (Guid id, Guid actionId, LearningVersionBody? body, LearningPlans s, CancellationToken ct) =>
                s.CompleteAction(id, actionId, body, ct))
            .WithName("completeDevelopmentAction")
            .WithDescription("Завдання, наставництво чи проєкт виконано (done_by = user). Коди: idp_not_found (404); idp_action_not_completable (курс, програма, уже виконана чи вилучена), " +
                             "idp_status_invalid, concurrency (409)." + Logged + " " + Hidden)
            .RequirePermission(Manage);
        p.MapPost("/{id:guid}/actions/{actionId:guid}/reopen", (Guid id, Guid actionId, LearningVersionBody? body, LearningPlans s, CancellationToken ct) =>
                s.ReopenAction(id, actionId, body, ct))
            .WithName("reopenDevelopmentAction")
            .WithDescription("Повернути помилково позначену вручну дію в активному плані. Коди: idp_not_found (404); idp_action_not_reopenable, concurrency (409)." + Logged + " " + Hidden)
            .RequirePermission(Manage);
        p.MapPost("/{id:guid}/reviews", (Guid id, DevelopmentPlanReviewBody body, LearningPlans s, CancellationToken ct) => s.Review(id, body, ct))
            .WithName("reviewDevelopmentPlan")
            .WithDescription("Перегляд активного плану: коментар (шифр), наступний перегляд (за замовчуванням +review-months), знімок прогресу; хто провів, стає власником. " +
                             "version обов'язкова. Коди: idp_not_found (404); version_required, comment_required, comment_invalid, next_review_invalid (422); idp_status_invalid, " +
                             "concurrency (409)." + Logged + " " + Hidden + Replay)
            .RequirePermission(Manage)
            .CheckPlanBeforeReplay()
            .WithIdempotency(required: false);
        p.MapPost("/{id:guid}/close", (Guid id, DevelopmentPlanCommentBody? body, LearningPlans s, CancellationToken ct) => s.Close(id, body, ct))
            .WithName("closeDevelopmentPlan")
            .WithDescription("Закриття активного плану з обов'язковим коментарем; підсумкової оцінки немає; навчання не скасовується. version обов'язкова. " +
                             "Коди: idp_not_found (404); version_required, comment_required, comment_invalid (422); idp_status_invalid, concurrency (409)." + Logged + " " + Hidden)
            .RequirePermission(Manage);

        // Свій план — дані самого користувача: лише автентифікація (access.me.read є в кожної ролі) і зв'язок з особою (без нього — linked = false / 404),
        // а не development.learning.self: керівник, HRBP чи адміністратор навчання без ролі employee теж бачать свій ІПР (Q-194).
        const string OwnData = "access.me.read";
        var me = g.MapGroup("/me/idp").RequireFeature(DevelopmentFeatureKeys.Idp);
        me.MapGet("/", (LearningPlans s, CancellationToken ct) => s.Mine(ct))
            .WithName("getMyDevelopmentPlan")
            .WithDescription("Свій активний ІПР і закриті (без чернеток, скасованих, вилучених елементів і зв'язку з резервом). changedSinceAcknowledged — «План змінено». " +
                             "Без зв'язку з особою — linked = false.")
            .RequirePermission(OwnData);
        me.MapPost("/acknowledge", (LearningVersionBody? body, LearningPlans s, CancellationToken ct) => s.Acknowledge(body, ct))
            .WithName("acknowledgeMyDevelopmentPlan")
            .WithDescription("Ознайомлення з активним планом; version обов'язкова — версія, яку бачив працівник. Коди: idp_not_found (404), version_required (422), " +
                             "concurrency (409).")
            .RequirePermission(OwnData);
    }
}
