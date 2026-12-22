using System.Text.Json;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Domain;
using Hrm.Modules.HrAdmin.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Hrm.Modules.HrAdmin.Application;

/// <summary>
/// Кадрові події (PR 1): журнал, картка, плитки, ручне відкриття й ручна обробка кроків. Видимість — у SQL за <c>hradmin.hr-event.read</c>
/// (дії — <c>handle</c>) і областю підрозділу події (і цільового для переведення); чужа подія — 404. ПІБ і посади — з Org за id, сум немає.
/// </summary>
internal sealed class HrEventService(
    HrAdminDbContext db, HrEventAccess access, HrEventCrypto crypto, IEmployeeDirectory people, IEmploymentFacts facts, IOrgDirectory org, HrEventChecker checker,
    HrEventRequestLink requests, RequestAccess requestAccess, IFeatureToggles toggles, HrEventJobs jobs, IAccessDirectory directory, IEnumerable<IHrEventSourceFeed> feeds, ISettings settings, TimeProvider time)
{
    private const int MaxLimit = 100;
    private const int MaxNote = 2000;

    // ---- Читання ----

    public async Task<HrEventsSummaryDto> Summary(CancellationToken ct)
    {
        var s = await access.Scopes(ct);
        var today = Kyiv.Today(time);
        var live = Live(access.Visible(s.Read)).AsNoTracking();
        var current = HrEventStepStatuses.Current.ToList();
        return new HrEventsSummaryDto(
            await live.CountAsync(ct),
            await live.CountAsync(e => e.Steps.Any(x => current.Contains(x.Status) && x.DueOn < today), ct),
            await live.CountAsync(e => e.Steps.Any(x => x.Code == HrEventSteps.Prepare && current.Contains(x.Status) && x.DueOn < today), ct),
            await live.CountAsync(e => e.Steps.Any(x => x.Code == HrEventSteps.OneC && current.Contains(x.Status)), ct),
            await live.CountAsync(e => e.MismatchCode != null, ct));
    }

    /// <summary>
    /// Лічильники для загальних плиток <c>/hr-control/summary</c>: незавершені події й події з простроченим кроком в області <c>hradmin.hr-event.read</c> —
    /// ті самі запити, що в <see cref="Summary"/>.
    /// </summary>
    /// <param name="requestOrigin">Рахувати й події з запитів HR: false, коли <c>hr-events.requests</c> вимкнено — тоді такий процес рахується як запит.</param>
    public async Task<(int Unfinished, int Overdue)> Counts(bool requestOrigin, CancellationToken ct)
    {
        var s = await access.Scopes(ct);
        var today = Kyiv.Today(time);
        var live = Live(access.Visible(s.Read)).AsNoTracking();
        if (!requestOrigin) live = live.Where(e => e.Origin != HrEventOrigins.Request);
        var current = HrEventStepStatuses.Current.ToList();
        return (await live.CountAsync(ct), await live.CountAsync(e => e.Steps.Any(x => current.Contains(x.Status) && x.DueOn < today), ct));
    }

    public async Task<HrEventPage> List(
        string? kind, string? status, string? step, Guid? departmentId, bool overdue, bool mismatch, bool missingDocuments, bool mine, string? cursor, int limit, CancellationToken ct)
    {
        var s = await access.Scopes(ct);
        var today = Kyiv.Today(time);
        var q = access.Visible(s.Read).AsNoTracking();
        status = string.IsNullOrWhiteSpace(status) ? "live" : status;
        if (status == "live") q = Live(q);
        else if (status != "all") q = q.Where(e => e.Status == status);
        if (!string.IsNullOrWhiteSpace(kind)) q = q.Where(e => e.Kind == kind);
        if (!string.IsNullOrWhiteSpace(step)) q = q.Where(e => e.CurrentStep == step);
        if (departmentId is { } dep) q = q.Where(e => e.DepartmentId == dep || e.TargetDepartmentId == dep);
        var current = HrEventStepStatuses.Current.ToList();
        // Прострочення буває лише в живої події (у закритої кроків, що виконуються, немає; фільтр — і про всяк випадок).
        if (overdue) q = Live(q).Where(e => e.Steps.Any(x => current.Contains(x.Status) && x.DueOn < today));
        // «Прострочено підготовку документів» — той самий предикат, що плитка missingDocuments у Summary: прострочений активний крок prepare живої події.
        if (missingDocuments) q = Live(q).Where(e => e.Steps.Any(x => x.Code == HrEventSteps.Prepare && current.Contains(x.Status) && x.DueOn < today));
        // «Розбіжності» — той самий предикат, що плитка mismatches у Summary: розбіжність із копією 1С у живої події.
        if (mismatch) q = Live(q).Where(e => e.MismatchCode != null);
        var me = s.Me;
        if (mine) q = q.Where(e => e.HandlerUserId == me);
        if (Cursor.Parse(cursor) is { } c) q = q.Where(e => e.EffectiveDate > c.Date || (e.EffectiveDate == c.Date && e.Id.CompareTo(c.Id) > 0));
        limit = Math.Clamp(limit, 1, MaxLimit);
        // xmin — у тому самому SELECT, що й дані списку: версія відповідає прочитаному рядку (без другого запиту, який міг би розійтися з першим).
        var rows = await q.Include(e => e.Steps).OrderBy(e => e.EffectiveDate).ThenBy(e => e.Id).Take(limit + 1)
            .Select(e => new { Event = e, Version = EF.Property<uint>(e, "xmin") }).ToListAsync(ct);
        var next = rows.Count > limit ? Cursor.Format(rows[limit - 1].Event.EffectiveDate, rows[limit - 1].Event.Id) : null;
        var page = rows.Take(limit).ToList();
        return new HrEventPage(await Items(page.Select(r => r.Event).ToList(), page.ToDictionary(r => r.Event.Id, r => r.Version), me, today, ct), next);
    }

    public async Task<HrEventCardDto> Card(Guid id, CancellationToken ct)
    {
        var s = await access.Scopes(ct);
        var e = await access.Visible(s.Read).Include(x => x.Steps).FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw HrEventAccess.NotFound();
        return await ToCard(e, s, ct);
    }

    // ---- Ручне відкриття ----

    public async Task<HrEventCardDto> Create(HrEventCreateBody body, CancellationToken ct)
    {
        var s = await access.Scopes(ct);
        var today = Kyiv.Today(time);
        var kind = body.Kind ?? "";
        if (!HrEventKinds.All.Contains(kind)) throw Invalid("Вкажіть вид: hire, transfer, salary_change або dismissal.");
        if (body.PersonId is not { } personId) throw Invalid("Вкажіть особу (personId).");
        if (body.EffectiveDate is not { } effective) throw Invalid("Вкажіть дату події (effectiveDate).");
        if (body.TemporaryUntil is { } until && until < effective) throw Invalid("Дата закінчення тимчасового переведення раніша за дату події.");
        if (body.TemporaryUntil is not null && kind != HrEventKinds.Transfer) throw Invalid("Тимчасовість буває лише в переведенні.");
        if (body.Note is { Length: > MaxNote }) throw Invalid($"Примітка до {MaxNote} символів.");

        // Особа поза Org і поза областю — однаковий 404 (не розкриваємо, чи особа існує). Область перевіряємо одразу після того, як відомі трудові
        // відносини й цільовий підрозділ, — до решти валідації, щоб відповідь для чужої особи не залежала від інших полів.
        var placement = kind is HrEventKinds.Hire or HrEventKinds.Transfer;
        if (!placement && (body.TargetDepartmentId ?? body.TargetPositionId ?? body.StaffingUnitId) is not null)
            throw Invalid("Цільові підрозділ, посада й штатна одиниця вказуються лише для прийому й переведення.");
        if (!HrEventCatalog.NeedsEmployment(kind) && body.EmploymentId is not null) throw Invalid("Для прийому трудових відносин ще немає: employmentId не вказується.");
        if (HrEventCatalog.NeedsEmployment(kind) && body.EmploymentId is null) throw Invalid("Вкажіть трудові відносини (employmentId).");

        if (await people.GetCard(personId, ct) is null) throw PersonNotFound();
        EmploymentInfo? employment = null;
        if (body.EmploymentId is { } employmentId)
        {
            employment = await people.GetEmployment(employmentId, ct);
            if (employment is null || employment.PersonId != personId) throw PersonNotFound();
        }
        var unit = body.StaffingUnitId is { } unitId ? await org.GetStaffingUnit(unitId, ct) : null;
        var targetDepartment = body.TargetDepartmentId ?? unit?.DepartmentId;
        if (kind == HrEventKinds.Hire && targetDepartment is null)
            throw body.StaffingUnitId is null ? Invalid("Вкажіть цільовий підрозділ (targetDepartmentId) або штатну одиницю.") : Invalid("Штатну одиницю не знайдено.");
        var department = kind == HrEventKinds.Hire ? targetDepartment!.Value : employment!.DepartmentId;
        var allowed = s.Handle.Allows(department) || (kind == HrEventKinds.Transfer && targetDepartment is { } t2 && s.Handle.Allows(t2));
        if (!allowed) throw PersonNotFound();
        if (access.IsSelf(personId)) throw new AppException("hr_event_self", "Подію про себе створює інший кадровик.", 403);

        if (body.StaffingUnitId is not null && unit is null) throw Invalid("Штатну одиницю не знайдено.");
        var targetPosition = body.TargetPositionId;
        if (unit is not null)
        {
            if (body.TargetDepartmentId is { } td && td != unit.DepartmentId) throw Invalid("Штатна одиниця з іншого підрозділу.");
            if (targetPosition is { } tp && unit.PositionId is { } up && tp != up) throw Invalid("Штатна одиниця іншої посади.");
            targetPosition ??= unit.PositionId;
        }
        if (placement && targetDepartment is null) throw Invalid("Вкажіть цільовий підрозділ (targetDepartmentId) або штатну одиницю.");
        if (targetDepartment is { } target && !await org.DepartmentExists(target, ct)) throw Invalid("Цільовий підрозділ не знайдено.");
        if (targetPosition is { } position && await org.GetPositionName(position, ct) is null) throw Invalid("Посаду не знайдено.");

        if (body.Force != true)
        {
            var from = effective.AddDays(-HrEventSettings.DuplicateWindowDays);
            var to = effective.AddDays(HrEventSettings.DuplicateWindowDays);
            // Дубль шукаємо лише серед подій, які користувач бачить: 409 не розкриває подій поза його областю.
            if (await Live(access.Visible(s.Read)).AnyAsync(e => e.PersonId == personId && e.Kind == kind && e.EffectiveDate >= from && e.EffectiveDate <= to, ct))
                throw new AppException("hr_event_duplicate", "Для цієї особи вже є відкрита подія того самого виду з близькою датою. Щоб створити ще одну, передайте force = true.", 409);
        }

        var cfg = await HrEventConfig.Load(settings, ct);
        var checks = await checker.Evaluate(kind, true, body.StaffingUnitId, targetDepartment, targetPosition, employment, effective, today, ct);
        var e = HrEvent.Open(kind, HrEventOrigins.Manual, null, null, personId, employment?.EmploymentId, department, placement ? targetDepartment : null,
            placement ? targetPosition : null, placement ? body.StaffingUnitId : null, effective, body.TemporaryUntil, cfg.StepsFor(kind), checks, false, s.Me,
            time.GetUtcNow(), today, cfg.Terms, ev => crypto.Protect(HrEventCrypto.Context(ev.Id, "note"), body.Note));
        db.HrEvents.Add(e);
        await Save(ct);
        return await ToCard(e, s, ct);
    }

    // ---- Дії ----

    public async Task<HrEventCardDto> Claim(Guid id, uint? version, CancellationToken ct)
    {
        var (s, e) = await Load(id, version, ct);
        // Уже мій виконавець — нічого не змінюємо: ні запису в історії, ні нової версії.
        if (!e.Claim(s.Me, time.GetUtcNow())) return await ToCard(e, s, ct);
        return await Commit(e, s, ct);
    }

    public async Task<HrEventCardDto> Complete(Guid id, string code, HrEventCompleteBody body, CancellationToken ct)
    {
        var (s, e) = await Load(id, body.Version, ct);
        await CompleteCore(e, s, code, body, await HrEventConfig.Load(settings, ct), ct);
        return await ToCard(e, s, ct);
    }

    /// <summary>
    /// Ручне закриття кроку без побудови картки (спільне для <see cref="Complete"/> і <see cref="CompleteBatch"/>): повертає нову версію події.
    /// Крок, що чекає адаптера (<c>waiting_adapter</c>), закривається лише з приміткою (422 <c>note_required</c>): система ще може зареєструвати наказ, і
    /// кадровик має пояснити, чому не чекає (ризик подвійного наказу — TDD «Зміни після рев'ю PR 3»).
    /// </summary>
    private async Task<uint> CompleteCore(HrEvent e, HrEventScopes s, string code, HrEventCompleteBody body, HrEventConfig cfg, CancellationToken ct)
    {
        if (body.Note is { Length: > MaxNote }) throw Invalid($"Примітка до {MaxNote} символів.");
        if (code == HrEventSteps.Confirm && e.MismatchCode is not null && string.IsNullOrWhiteSpace(body.Note))
            throw new AppException("note_required", "Звірка не знайшла зміну в копії 1С: опишіть, чому крок закривається вручну.", 422);
        if (e.IsLive && e.Active is { Status: HrEventStepStatuses.WaitingAdapter } waiting && waiting.Code == code && string.IsNullOrWhiteSpace(body.Note))
            throw new AppException("note_required",
                "Крок чекає відповіді системи: вона ще може зареєструвати документ. Перевірте в системі й опишіть, чому крок закривається вручну.", 422);
        var reference = code is HrEventSteps.OneC or HrEventSteps.DocNet ? body.Reference?.Trim() : null;
        var referenceDate = code == HrEventSteps.OneC ? body.ReferenceDate : null;
        e.CompleteStep(code, HrEventDoneOrigins.Manual, s.Me, time.GetUtcNow(), Kyiv.Today(time), cfg.Terms, string.IsNullOrEmpty(reference) ? null : reference, referenceDate,
            crypto.Protect(HrEventCrypto.StepContext(e.Id, code, "note"), body.Note));
        await Persist(e, ct);
        return db.Entry(e).Property<uint>("xmin").CurrentValue;
    }

    public async Task<HrEventCardDto> Skip(Guid id, string code, HrEventReasonBody body, CancellationToken ct)
    {
        var (s, e) = await Load(id, body.Version, ct);
        if (body.Reason is { Length: > MaxNote }) throw Invalid($"Причина до {MaxNote} символів.");
        var cfg = await HrEventConfig.Load(settings, ct);
        e.SkipStep(code, s.Me, time.GetUtcNow(), Kyiv.Today(time), cfg.Terms, crypto.Protect(HrEventCrypto.StepContext(e.Id, code, "skip_reason"), body.Reason));
        return await Commit(e, s, ct);
    }

    public async Task<HrEventCardDto> Reopen(Guid id, string code, uint? version, CancellationToken ct)
    {
        var (s, e) = await Load(id, version, ct);
        var cfg = await HrEventConfig.Load(settings, ct);
        e.ReopenStep(code, s.Me, time.GetUtcNow(), Kyiv.Today(time), cfg.Terms);
        return await Commit(e, s, ct);
    }

    public async Task<HrEventCardDto> Cancel(Guid id, HrEventReasonBody body, CancellationToken ct)
    {
        var (s, e) = await Load(id, body.Version, ct);
        if (body.Reason is { Length: > MaxNote }) throw Invalid($"Причина до {MaxNote} символів.");
        e.Cancel(s.Me, time.GetUtcNow(), crypto.Protect(HrEventCrypto.Context(e.Id, "cancel_reason"), body.Reason));
        return await Commit(e, s, ct);
    }

    /// <summary>Повтор кроку <c>onec</c>/<c>docnet</c>, на якому адаптер не впорався (<c>failed</c>): крок знову активний, фаза <c>adapters</c> передасть його ще раз.</summary>
    public async Task<HrEventCardDto> Retry(Guid id, string code, uint? version, CancellationToken ct)
    {
        var (s, e) = await Load(id, version, ct);
        e.RetryAdapter(code, s.Me, time.GetUtcNow());
        return await Commit(e, s, ct);
    }

    /// <summary>
    /// Пакетна позначка (PR 3): «внесено в 1С» чи «підписано в DocNet» для до <c>hr-events.batch-max</c> подій. Кожен елемент — окрема транзакція з тими
    /// самими правилами, що й <see cref="Complete"/>; відповідь — результат по кожному. Один рядок журналу обмінів (<c>mark</c>) з id успішних.
    /// </summary>
    public async Task<HrEventBatchResultDto> CompleteBatch(HrEventBatchCompleteBody body, CancellationToken ct)
    {
        var s = await access.Scopes(ct);
        if (!s.Handle.Unrestricted && s.Handle.DepartmentIds.Count == 0) throw new ForbiddenException();
        var code = body.Code ?? "";
        if (code is not (HrEventSteps.OneC or HrEventSteps.DocNet)) throw Invalid("Пакетно позначаються лише кроки onec і docnet.");
        var cfg = await HrEventConfig.Load(settings, ct);
        var items = body.Items ?? [];
        if (items.Count == 0) throw Invalid("Вкажіть події (items).");
        if (items.Count > cfg.BatchMax) throw Invalid($"Не більше {cfg.BatchMax} подій за раз.");
        if (items.Where(i => i.Id is not null).GroupBy(i => i.Id).Any(g => g.Count() > 1)) throw Invalid("Подія повторюється в пакеті.");

        var results = new List<HrEventBatchItemResultDto>();
        foreach (var item in items)
        {
            if (item.Id is not { } id)
            {
                results.Add(new HrEventBatchItemResultDto(null, "error", "validation", null));
                continue;
            }
            try
            {
                // Область і налаштування — один раз на пакет; картка не будується (лише нова версія).
                var e = await LoadIn(s, id, item.Version, ct);
                var version = await CompleteCore(e, s, code, new HrEventCompleteBody(item.Version, item.Reference, item.ReferenceDate, item.Note), cfg, ct);
                results.Add(new HrEventBatchItemResultDto(id, "ok", null, version));
            }
            catch (AppException ex)
            {
                results.Add(new HrEventBatchItemResultDto(id, "error", ex.Code, null));
            }
            finally
            {
                // Невдалий елемент не повинен потрапити в збереження наступного.
                db.ChangeTracker.Clear();
            }
        }
        var ok = results.Where(r => r.Status == "ok").Select(r => r.Id!.Value).ToList();
        db.HrEventExchanges.Add(new HrEventExchange(ok, false, code, HrEventAdapters.Manual, HrEventExchangeOperations.Mark, null,
            ok.Count > 0 ? HrEventExchangeStatuses.Ok : HrEventExchangeStatuses.Failed, ok.Count > 0 ? null : "no_items_completed", null, s.Me, time.GetUtcNow()));
        await db.SaveChangesAsync(ct);
        return new HrEventBatchResultDto(ok.Count, results.Count - ok.Count, results);
    }

    /// <summary>Журнал обмінів події (експорти, виклики адаптерів, позначки): лише коди, без ПД. Потрібен <c>handle</c> в області події.</summary>
    public async Task<IReadOnlyList<HrEventExchangeDto>> Exchanges(Guid id, CancellationToken ct)
    {
        var s = await access.Scopes(ct);
        if (!await access.Visible(s.Handle).AnyAsync(e => e.Id == id, ct)) throw HrEventAccess.NotFound();
        // event_ids @> array[id]: так працює GIN-індекс (= any(event_ids) його не використовує); рядок однієї події теж має event_ids = [id].
        var rows = await db.HrEventExchanges.FromSql($"select *, xmin from hradmin.hr_event_exchange where event_ids @> array[{id}]::uuid[]").AsNoTracking()
            .OrderByDescending(x => x.At).ThenByDescending(x => x.Id).Take(200).ToListAsync(ct);
        var users = (await directory.GetUsers(rows.Where(r => r.ByUserId != null).Select(r => r.ByUserId!.Value).Distinct().ToList(), ct)).ToDictionary(u => u.UserId, u => u.Name);
        // Кількість подій пакетного рядка — лише автору пакета: пакет міг містити події поза областю того, хто дивиться.
        return rows.Select(r => new HrEventExchangeDto(r.Id, r.System, r.Adapter, r.Operation, r.Format, r.Status, r.ErrorCode, r.ExternalRef,
            r.EventId is not null ? 1 : r.ByUserId == s.Me ? r.EventIds.Length : null, r.ByUserId, r.ByUserId is { } b ? users.GetValueOrDefault(b) : null, r.At)).ToList();
    }

    /// <summary>
    /// «Оновити зараз»: <c>hr-events-sync</c> у запиті (Web-хост без Hangfire, як «Перевірити зараз» контролю даних). Не частіше ніж раз на 60 с (429
    /// <c>hr_events_sync_too_soon</c>); поки триває інший запуск — 409 <c>hr_events_sync_running</c>. Потрібен <c>handle</c> у будь-якій області.
    /// </summary>
    public async Task<HrEventsSyncResultDto> RunSync(CancellationToken ct)
    {
        var s = await access.Scopes(ct);
        if (!s.Handle.Unrestricted && s.Handle.DepartmentIds.Count == 0) throw new ForbiddenException();
        var since = time.GetUtcNow().AddSeconds(-HrEventSettings.ManualSyncPauseSeconds);
        if (await db.CheckRuns.AsNoTracking().AnyAsync(r => r.Job == CheckJobs.HrEventsSync && r.Manual && r.StartedAt > since, ct))
            throw new AppException("hr_events_sync_too_soon", $"Оновлення запускали менше ніж {HrEventSettings.ManualSyncPauseSeconds} секунд тому.", 429);
        var opened = await jobs.TrySync(true, ct) ?? throw new AppException("hr_events_sync_running", "Оновлення вже виконується. Спробуйте за хвилину.", 409);
        return new HrEventsSyncResultDto(opened, time.GetUtcNow());
    }

    // ---- Спільне ----

    private static IQueryable<HrEvent> Live(IQueryable<HrEvent> q) =>
        q.Where(e => e.Status == HrEventStatuses.Open || e.Status == HrEventStatuses.InProgress || e.Status == HrEventStatuses.AwaitingConfirmation);

    private static AppException Invalid(string message) => new("validation", message, 422);

    private static NotFoundException PersonNotFound() => new("hr_event_person_not_found", "Особу чи трудові відносини не знайдено у вашій області.");

    private async Task<(HrEventScopes, HrEvent)> Load(Guid id, uint? version, CancellationToken ct)
    {
        var s = await access.Scopes(ct);
        return (s, await LoadIn(s, id, version, ct));
    }

    private async Task<HrEvent> LoadIn(HrEventScopes s, Guid id, uint? version, CancellationToken ct)
    {
        var e = await access.Visible(s.Handle).Include(x => x.Steps).FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw HrEventAccess.NotFound();
        // version обов'язковий у кожній дії (оптимістична конкуренція): без нього — 422, після перевірки області (чужа подія — однаковий 404).
        if (version is not { } v) throw Invalid("Вкажіть версію події (version).");
        db.Entry(e).Property<uint>("xmin").OriginalValue = v;
        return e;
    }

    private async Task<HrEventCardDto> Commit(HrEvent e, HrEventScopes s, CancellationToken ct)
    {
        await Persist(e, ct);
        return await ToCard(e, s, ct);
    }

    private async Task Persist(HrEvent e, CancellationToken ct)
    {
        db.Touch(e);
        db.TrackNewLog(e);
        // Подія з запиту HR виконана — запит стає виконаним у тій самій транзакції (CompleteByHrEvent).
        await requests.AfterChange(e, ct);
        await Save(ct);
    }

    private async Task Save(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new AppException("version_conflict", "Подію вже змінено: оновіть сторінку.", 409); }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new AppException("version_conflict", "Подію вже змінено: оновіть сторінку.", 409);
        }
    }

    private async Task<IReadOnlyList<HrEventItemDto>> Items(IReadOnlyList<HrEvent> events, IReadOnlyDictionary<Guid, uint> versions, Guid me, DateOnly today, CancellationToken ct)
    {
        var cards = (await people.GetCards(events.Where(e => e.PersonId != null).Select(e => e.PersonId!.Value).Distinct().ToList(), ct)).ToDictionary(c => c.PersonId);
        var departments = await facts.GetDepartmentNames(events.SelectMany(e => new[] { e.DepartmentId, e.TargetDepartmentId ?? e.DepartmentId }).Distinct().ToList(), ct);
        var positions = await facts.GetPositionNames(events.Where(e => e.TargetPositionId != null).Select(e => e.TargetPositionId!.Value).Distinct().ToList(), ct);
        var users = (await directory.GetUsers(events.Where(e => e.HandlerUserId != null).Select(e => e.HandlerUserId!.Value).Distinct().ToList(), ct)).ToDictionary(u => u.UserId);
        var sourceNames = await SourceNames(feeds, events, ct);
        return events.Select(e =>
        {
            var card = e.PersonId is { } p && cards.TryGetValue(p, out var c) ? c : null;
            var personName = card?.FullName ?? (e.SourceRef is { } sr ? sourceNames.GetValueOrDefault(sr) : null);
            // Закрита подія не має кроку, що виконується: термін і прострочення не показуємо.
            var active = e.IsLive ? e.Active : null;
            return new HrEventItemDto(e.Id, HrEventNumber.Format(e.Number), e.Kind, HrEventCatalog.KindName(e.Kind), e.Origin, e.Status, e.CurrentStep,
                e.CurrentStep is { } cs ? HrEventCatalog.StepName(cs) : null, active?.DueOn, active?.IsOverdue(today) == true, e.PersonId, personName, card?.PositionName,
                e.DepartmentId, departments.GetValueOrDefault(e.DepartmentId), e.TargetDepartmentId,
                e.TargetDepartmentId is { } td ? departments.GetValueOrDefault(td) : null, e.TargetPositionId,
                e.TargetPositionId is { } tp ? positions.GetValueOrDefault(tp) : null, e.EffectiveDate, e.HandlerUserId,
                e.HandlerUserId is { } h && users.TryGetValue(h, out var u) ? u.Name : null, e.HandlerUserId == me, e.Checks, e.MismatchCode, e.Backfilled, e.CreatedAt,
                versions[e.Id]);
        }).ToList();
    }

    /// <summary>
    /// ПІБ для прийому без особи в Org — зі стрічки Onboarding наживо (лише для показу, без збереження в HR Admin). Стрічки немає — без імені.
    /// </summary>
    internal static async Task<IReadOnlyDictionary<string, string>> SourceNames(IEnumerable<IHrEventSourceFeed> feeds, IReadOnlyList<HrEvent> events, CancellationToken ct)
    {
        var refs = events.Where(e => e.PersonId is null && HrEventSourceRefs.IsOnboarding(e.SourceRef)).Select(e => e.SourceRef!).Distinct().ToList();
        if (refs.Count == 0 || feeds.FirstOrDefault() is not { } feed) return new Dictionary<string, string>();
        return await feed.GetDisplayNames(refs, ct);
    }

    private async Task<HrEventCardDto> ToCard(HrEvent e, HrEventScopes s, CancellationToken ct)
    {
        var today = Kyiv.Today(time);
        var item = (await Items([e], new Dictionary<Guid, uint> { [e.Id] = db.Entry(e).Property<uint>("xmin").CurrentValue }, s.Me, today, ct))[0];
        var log = await db.HrEventLogs.AsNoTracking().Where(l => l.EventId == e.Id).OrderBy(l => l.At).ThenBy(l => l.Id).ToListAsync(ct);
        var steps = e.Steps.OrderBy(x => x.Seq).ToList();
        var live = e.IsLive;
        var actorIds = log.Where(l => l.ByUserId != null).Select(l => l.ByUserId!.Value).Concat(steps.Where(x => x.DoneBy != null).Select(x => x.DoneBy!.Value))
            .Concat(e.AccessDoneBy is { } changedBy ? [changedBy] : []).Distinct().ToList();
        var actors = (await directory.GetUsers(actorIds, ct)).ToDictionary(u => u.UserId, u => u.Name);
        var stepDtos = steps.Select(x => new HrEventStepDto(x.Code, HrEventCatalog.StepName(x.Code), x.Seq, x.Status, x.ActivatedAt, x.DueOn, live && x.IsOverdue(today), x.DoneAt,
            x.DoneBy, x.DoneBy is { } d ? actors.GetValueOrDefault(d) : null, x.DoneOrigin, x.Reference, x.ReferenceDate,
            crypto.Unprotect(HrEventCrypto.StepContext(e.Id, x.Code, "note"), x.Note), crypto.Unprotect(HrEventCrypto.StepContext(e.Id, x.Code, "skip_reason"), x.SkipReason), x.ExternalRef))
            .ToList();
        // Запит-джерело — лише тому, хто може його відкрити (Q-260): інакше ні id, ні службового ключа з GUID, ні номера.
        var request = e.RequestId is { } rid ? await HrEventRequestLink.SourceFor(requestAccess, toggles, rid, ct) : null;
        var hideRequest = request is null && (e.RequestId is not null || HrEventSourceRefs.IsRequest(e.SourceRef));
        var sourceRef = hideRequest && HrEventSourceRefs.IsRequest(e.SourceRef) ? null : e.SourceRef;
        var history = log.Select(l => new HrEventLogDto(l.Kind, l.Step, l.ByUserId, l.ByUserId is { } b ? actors.GetValueOrDefault(b) : null, l.At,
            hideRequest ? WithoutRequest(LogData(l.DataJson)) : LogData(l.DataJson))).ToList();
        var canHandle = HrEventAccess.Allows(s.Handle, e);
        var active = live ? e.Active : null;
        var lastClosed = steps.Where(x => HrEventStepStatuses.IsClosed(x.Status)).LastOrDefault();
        var reopen = canHandle && live && lastClosed is not null && !(lastClosed.Code == HrEventSteps.OneC
                && (lastClosed.DoneOrigin == HrEventDoneOrigins.Source || e.SourceOrderAckSeenAt is not null || HrEventSourceRefs.IsOnboarding(e.SourceRef)))
            ? lastClosed.Code : null;
        // Кожен прапорець — лише для живої події (active == null для закритої).
        var actions = new HrEventActionsDto(
            canHandle && live && e.HandlerUserId != s.Me, canHandle && live && active is not null, canHandle && live && active?.Code == HrEventSteps.DocNet, reopen,
            canHandle && live && e.CanCancelManually,
            live && active?.Code is HrEventSteps.OneC or HrEventSteps.DocNet, live && active?.Code == HrEventSteps.OneC,
            live && active?.Code == HrEventSteps.Confirm && e.MismatchCode is not null,
            canHandle && live && active?.Status == HrEventStepStatuses.Failed);
        return new HrEventCardDto(item, sourceRef, request?.Id, e.EmploymentId, e.StaffingUnitId, e.TemporaryUntil, crypto.Unprotect(HrEventCrypto.Context(e.Id, "note"), e.Note),
            crypto.Unprotect(HrEventCrypto.Context(e.Id, "cancel_reason"), e.CancelReason), e.DoneAt, e.CancelledAt, stepDtos, history, actions,
            db.Entry(e).Property<uint>("xmin").CurrentValue, e.SourceStatus, e.SourceSyncedAt, e.SourceAttachedAt, request,
            e.AccessStatus is { } access && await toggles.IsEnabled(HrEventFeatureKeys.AccessChanges, ct)
                ? new HrEventAccessChangeDto(access, e.AccessDueOn, access == HrEventAccessStates.Open && e.AccessDueOn < today, e.AccessDoneAt,
                    e.AccessDoneBy is { } doneBy ? actors.GetValueOrDefault(doneBy) : null)
                : null);
    }

    private static IReadOnlyDictionary<string, string?> WithoutRequest(IReadOnlyDictionary<string, string?> data) =>
        data.Where(kv => !HrEventSourceRefs.IsRequest(kv.Value) && !string.Equals(kv.Key, "requestId", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(kv => kv.Key, kv => kv.Value);

    private static IReadOnlyDictionary<string, string?> LogData(string json)
    {
        var result = new Dictionary<string, string?>();
        if (string.IsNullOrWhiteSpace(json)) return result;
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return result;
        foreach (var p in doc.RootElement.EnumerateObject())
            result[p.Name] = p.Value.ValueKind switch { JsonValueKind.Null => null, JsonValueKind.String => p.Value.GetString(), _ => p.Value.GetRawText() };
        return result;
    }
}
