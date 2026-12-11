using System.Text.Json.Nodes;
using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.HrAdmin.Contracts.VeteransFeed;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Veterans.Contracts;
using Hrm.Modules.Veterans.Domain;
using Hrm.Modules.Veterans.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Idempotency;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.Veterans.Application;

/// <summary>
/// Підказки з військового обліку (ADR-0020). Область — <c>IDataScope</c> дозволу <c>veterans.suggestion.handle</c> за знімком підрозділу підказки (без підрозділу — лише
/// область «все»); чуже й відсутнє — однаковий 404 <c>veteran_suggestion_not_found</c>. Порядок кожної дії: права й область → журнал доступу (fail-closed) → стан → зміна.
/// </summary>
internal sealed class VeteranSuggestionService(
    VeteransDbContext db, VeteransAccess access, VeteranCaseService cases, VeteranViews views, VeteranCursor cursors, IAccessLog accessLog,
    VeteranAccessJournal journal, VeteranHistory history, IEmployeeDirectory directory, TimeProvider time)
{
    public const string EntityType = "veteran_suggestion";
    private const int PageSize = 25;

    private sealed record ListCursor(DateTimeOffset CreatedAt, Guid Id);

    public async Task<VeteranSuggestionListResult> List(string? status, string? cursor, CancellationToken ct)
    {
        var scope = await access.Suggestions(ct);
        status = string.IsNullOrWhiteSpace(status) ? SuggestionStatuses.Open : VeteranRules.OneOf(status, SuggestionStatuses.All, "Статус підказки");
        var q = InScope(db.Suggestions.AsNoTracking(), scope).Where(x => x.Status == status);
        var total = await q.CountAsync(ct);
        if (cursors.Unprotect<ListCursor>(cursor) is { } after)
        {
            var at = after.CreatedAt;
            var id = after.Id;
            q = q.Where(x => x.CreatedAt < at || (x.CreatedAt == at && x.Id.CompareTo(id) < 0));
        }
        var rows = await q.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).Take(PageSize + 1).ToListAsync(ct);
        var more = rows.Count > PageSize;
        rows = rows.Take(PageSize).ToList();
        var next = more ? cursors.Protect(new ListCursor(rows[^1].CreatedAt, rows[^1].Id)) : null;
        // Fail-closed: рядок журналу на кожну підказку сторінки до відповіді.
        await accessLog.RecordMany(EntityType, rows.Count == 0 ? [Guid.Empty] : rows.Select(r => r.Id).ToList(), AccessActions.List,
            $"status={status};cursor={(cursor is null ? "-" : "set")};count={rows.Count};total={total}", ct);
        return new VeteranSuggestionListResult(await Dtos(rows, ct), next, total);
    }

    public async Task<VeteranSuggestionPersonDto> ReadPerson(Guid id, CancellationToken ct)
    {
        var scope = VeteransAccess.Intersect(await access.Suggestions(ct), await access.Reveal(ct));
        var s = await Find(id, scope, ct, track: false);
        // Fail-closed: view_person записано до того, як ім'я прочитано з Org.
        await accessLog.Record(EntityType, s.Id, AccessActions.ViewPerson, ct);
        var card = await directory.GetCard(s.PersonId, ct);
        var contact = (await directory.GetContacts([s.PersonId], ct)).FirstOrDefault();
        return new VeteranSuggestionPersonDto(card?.FullName ?? "—", card?.DepartmentName, card?.PositionName, contact?.Email);
    }

    public async Task<VeteranSuggestionAcceptResult> Accept(Guid id, VeteranSuggestionAcceptRequest body, CancellationToken ct)
    {
        var s = await Find(id, await access.Suggestions(ct), ct);
        await accessLog.Record(EntityType, s.Id, AccessActions.View, ct);
        s.EnsureOpen();
        var me = access.Me;
        var now = time.GetUtcNow();
        VeteranCaseDto card;
        try
        {
            if (s.Kind == SuggestionKinds.UpdateCategory)
            {
                if (body.Version is not { } version) throw new AppException("validation", "Вкажіть версію картки (version).", 400);
                if (s.CaseId is not { } caseId) throw VeteransAccess.CaseNotFound();
                var category = body.Category is null ? SuggestionChanges.CategoryFor(s.Change) : VeteranRules.OneOf(body.Category, VeteranCategories.All, "Категорія");
                card = await cases.Update(caseId, new VeteranCaseUpdateRequest(version, category, null, null, null, null, null, null), ct, (c, changed) =>
                {
                    // Категорія вже така: картка не змінюється, але рішення координатора лишає слід в історії.
                    if (!changed) history.Add(c.Id, null, me, CaseEventKinds.CategoryConfirmed, [VeteranHistory.Change("category", c.Category, c.Category)]);
                    s.Accept(c.Id, me, now);
                });
            }
            else
            {
                // Картка лише за згодою людини (ADR-0020, п. 6): без дати згоди — 400.
                if (body.ConsentGivenOn is not { } consent) throw new AppException("validation", "Дата згоди обов'язкова: картка створюється лише за згодою людини.", 400);
                var request = new VeteranCaseCreateRequest(s.PersonId, consent, body.Category ?? SuggestionChanges.CategoryFor(s.Change), body.PreferredContact, body.CoordinatorUserId,
                    body.NextMeetingOn, body.SubscribePosts, body.DeliveryEmail, body.Stage);
                card = await cases.Create(request, VeteranCaseSources.MilitarySuggestion, c => s.Accept(c.Id, me, now), ct);
            }
        }
        catch (DbUpdateConcurrencyException)
        {
            // Підказку паралельно відхилили, прийняли чи закрила джоба (xmin підказки); конфлікт самої картки Cases уже видав як veteran_case_version_conflict.
            db.ChangeTracker.Clear();
            throw Handled();
        }
        catch (AppException e) when (e.Code == "veteran_case_exists")
        {
            // Два одночасні прийняття однієї підказки: друге впирається в унікальну активну картку. Якщо підказку вже оброблено — це 409 handled.
            if (!await db.Suggestions.AsNoTracking().AnyAsync(x => x.Id == s.Id && x.Status == SuggestionStatuses.Open, ct)) throw Handled();
            throw;
        }
        return new VeteranSuggestionAcceptResult((await Dtos([s], ct))[0], card);
    }

    public async Task<VeteranSuggestionDto> Dismiss(Guid id, VeteranSuggestionDismissRequest body, CancellationToken ct)
    {
        var s = await Find(id, await access.Suggestions(ct), ct);
        await accessLog.Record(EntityType, s.Id, AccessActions.View, ct);
        s.EnsureOpen();
        var reason = VeteranRules.OneOf(body.Reason, SuggestionDismissReasons.All, "Причина");
        s.Dismiss(reason, access.Me, time.GetUtcNow());
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            throw Handled();
        }
        return (await Dtos([s], ct))[0];
    }

    /// <summary>
    /// Для фільтра перед платформним повтором (<c>Idempotency-Key</c>), лише коли сховище ідемпотентності вже має завершену відповідь на (виконавець, ключ):
    /// область підказки (404, і повтору немає) і рядок <c>view</c> підказки, а для картки з відповіді (200 — <c>case.id</c>, збережений 409 —
    /// <c>existingCaseId</c>) — рядок <c>view</c> картки, якщо користувач бачить її з <c>case.read</c> в області (або веде). Так збережена відповідь іде лише після
    /// запису в журнал доступу.
    /// </summary>
    public async Task EnsureLoggedBeforeReplay(Guid id, StoredResponse stored, CancellationToken ct)
    {
        var s = await Find(id, await access.Suggestions(ct), ct, track: false);
        await accessLog.Record(EntityType, s.Id, AccessActions.View, ct);
        if (ReplayedCaseId(stored) is { } caseId
            && await db.Cases.AsNoTracking().InScope(await access.Read(ct), access.Me).AnyAsync(c => c.Id == caseId, ct))
            await journal.View(caseId, ct);
    }

    private static Guid? ReplayedCaseId(StoredResponse stored)
    {
        try
        {
            var body = JsonNode.Parse(stored.Body);
            var id = stored.Status is >= 200 and < 300 ? body?["case"]?["id"] : body?["existingCaseId"];
            return id is JsonValue v && v.TryGetValue<string>(out var text) && Guid.TryParse(text, out var g) ? g : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static AppException Handled() => new("veteran_suggestion_handled", "Підказку вже оброблено.", 409);

    private async Task<MilitarySuggestion> Find(Guid id, DepartmentScope scope, CancellationToken ct, bool track = true)
    {
        var q = InScope(db.Suggestions, scope);
        if (!track) q = q.AsNoTracking();
        return await q.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw VeteransAccess.SuggestionNotFound();
    }

    internal static IQueryable<MilitarySuggestion> InScope(IQueryable<MilitarySuggestion> q, DepartmentScope s)
    {
        if (s.Unrestricted) return q;
        var ids = s.DepartmentIds.ToList();
        return q.Where(x => x.DepartmentId != null && ids.Contains(x.DepartmentId.Value));
    }

    /// <summary>Код картки — лише якщо користувач бачить картку з <c>case.read</c> (або веде її).</summary>
    private async Task<IReadOnlyList<VeteranSuggestionDto>> Dtos(IReadOnlyList<MilitarySuggestion> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return [];
        var caseIds = rows.Where(r => r.CaseId is not null).Select(r => r.CaseId!.Value).Distinct().ToList();
        var codes = caseIds.Count == 0
            ? new Dictionary<Guid, long>()
            : await db.Cases.AsNoTracking().InScope(await access.Read(ct), access.Me).Where(c => caseIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Code, ct);
        var departments = await views.DepartmentNames(rows.Select(r => r.DepartmentId), ct);
        return rows.Select(r =>
        {
            var visible = r.CaseId is { } c && codes.ContainsKey(c);
            return new VeteranSuggestionDto(r.Id, r.Kind, r.Change, r.ChangedOn, r.DepartmentId is { } d ? departments.GetValueOrDefault(d) : null, visible ? r.CaseId : null,
                visible ? codes[r.CaseId!.Value] : null, r.Status, r.CreatedAt, r.DismissReason, r.HandledAt);
        }).ToList();
    }
}

/// <summary>
/// Джоба <c>veterans-military-link</c> (ADR-0020): читає стрічку HR Admin сторінками по 200 і на кожну зміну створює підказку (унікальний <c>feed_change_id</c>).
/// Перший запуск — від <c>now − veterans.military-link.lookback-days</c>. Кожен наступний перечитує вікно перекриття від <c>момент курсора −
/// veterans.military-link.overlap-hours</c>: <c>military_change.at</c> — початок транзакції імпорту, а імпорти різних джерел ідуть паралельно, тож зміна з ранішим
/// <c>at</c> може закомітитись уже після того, як курсор її минув. Уже відомі зміни (є підказка) пропускаються без жодних наслідків. Курсор зберігається в тій
/// самій транзакції, що й підказки сторінки, і назад не рухається. Нова зміна особи закриває її попередню відкриту підказку як <c>duplicate</c> (система).
/// Новий курсор без жодної прочитаної зміни не зберігається; пошкоджений — замінюється вікном lookback (попередження в журналі, без даних).
/// </summary>
internal sealed class VeteranMilitaryLink(
    VeteransDbContext db, IMilitaryServiceFeed feed, IEmploymentFacts facts, ISettings settings, TimeProvider time, ILogger<VeteranMilitaryLink> logger)
{
    public const int Page = 200;
    private const int MaxPages = 1000;

    public async Task<int> Run(CancellationToken ct)
    {
        // Без hr-military (і його юридичного замка) нічого не читаємо й нового стану не створюємо.
        if (!await feed.IsAvailable(ct)) return 0;
        var now = time.GetUtcNow();
        var today = Kyiv.Today(time);
        var state = await db.FeedStates.FirstOrDefaultAsync(x => x.Key == FeedState.MilitaryKey, ct);
        var isNew = state is null;
        string cursor;
        if (state is null)
        {
            cursor = await LookbackCursor(now, ct);
            state = new FeedState(FeedState.MilitaryKey, cursor);
        }
        else if (feed.CursorTime(state.Cursor) is { } at)
        {
            var hours = Math.Clamp(await settings.Get(VeteransSettings.MilitaryLinkOverlapHours, VeteransSettings.DefaultMilitaryLinkOverlapHours, ct), 0, 24 * 14);
            // Раніший з двох: збережений курсор чи момент курсора мінус перекриття.
            cursor = hours == 0 ? state.Cursor : feed.CursorAt(at.AddHours(-hours));
        }
        else
        {
            logger.LogWarning("veterans-military-link: збережений курсор стрічки недійсний; читання почнеться з вікна lookback");
            cursor = await LookbackCursor(now, ct);
            state.MoveTo(cursor);
        }
        var savedAt = feed.CursorTime(state.Cursor);

        var created = 0;
        for (var i = 0; i < MaxPages; i++)
        {
            var page = await feed.ListServiceChanges(cursor, Page, ct);
            if (page.NextCursor is { } next) cursor = next;
            if (isNew)
            {
                // Новий курсор зберігаємо лише тоді, коли стрічка щось віддала: порожня сторінка (зокрема з вимкненої стрічки) стану не створює.
                if (page.Items.Count == 0) break;
                db.FeedStates.Add(state);
                isNew = false;
            }
            var items = page.Items.Where(x => SuggestionChanges.All.Contains(x.Change)).ToList();
            var added = await Apply(items, today, now, ct);
            // Курсор назад не рухається: перечитане вікно перекриття закінчується не раніше за збережену позицію.
            if (page.NextCursor is { } moved && feed.CursorTime(moved) is { } movedAt && (savedAt is null || movedAt >= savedAt))
            {
                state.MoveTo(moved);
                savedAt = movedAt;
            }
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (VeteranDb.IsUnique(ex) || ex is DbUpdateConcurrencyException)
            {
                // Паралельний запуск уже обробив сторінку: наступний запуск продовжить з його курсора. Лише лічильники й тип помилки, без даних.
                logger.LogWarning("veterans-military-link: конфлікт з паралельним запуском ({ErrorType}) на сторінці {Page}; сторінку ({Items} змін, {Added} нових підказок) " +
                                  "не збережено, раніше в цьому запуску створено {Created}; наступний запуск продовжить", ex.GetType().Name, i + 1, page.Items.Count, added, created);
                db.ChangeTracker.Clear();
                return created;
            }
            created += added;
            if (page.Items.Count < Page) break;
        }
        return created;
    }

    private async Task<string> LookbackCursor(DateTimeOffset now, CancellationToken ct)
    {
        var days = Math.Clamp(await settings.Get(VeteransSettings.MilitaryLinkLookbackDays, VeteransSettings.DefaultMilitaryLinkLookbackDays, ct), 0, 365);
        return feed.CursorAt(now.AddDays(-days));
    }

    private async Task<int> Apply(IReadOnlyList<MilitaryServiceChange> items, DateOnly today, DateTimeOffset now, CancellationToken ct)
    {
        if (items.Count == 0) return 0;
        var ids = items.Select(x => x.ChangeId).ToList();
        // Уже відомі зміни (перечитане вікно перекриття, повторний запуск) пропускаються повністю: ні нової підказки, ні закриття старих.
        var known = (await db.Suggestions.AsNoTracking().Where(x => ids.Contains(x.FeedChangeId)).Select(x => x.FeedChangeId).ToListAsync(ct)).ToHashSet();
        var fresh = items.Where(x => !known.Contains(x.ChangeId)).ToList();
        if (fresh.Count == 0) return 0;
        var persons = fresh.Select(x => x.PersonId).Distinct().ToList();
        var closed = VeteranStages.Closed;
        var active = (await db.Cases.AsNoTracking().Where(c => persons.Contains(c.PersonId) && c.Stage != closed)
                .Select(c => new { c.PersonId, c.Id, c.Category, c.DepartmentId }).ToListAsync(ct))
            .ToDictionary(c => c.PersonId);
        var placements = (await facts.GetPlacements(persons, today, ct)).ToDictionary(p => p.PersonId);
        var open = (await db.Suggestions.Where(x => persons.Contains(x.PersonId) && x.Status == SuggestionStatuses.Open).ToListAsync(ct))
            .GroupBy(x => x.PersonId).ToDictionary(g => g.Key, g => g.ToList());
        var added = 0;
        foreach (var item in fresh)
        {
            // Нова зміна робить попередні відкриті підказки особи неактуальними — і тоді, коли нової підказки не буде (категорія вже відповідає).
            if (open.TryGetValue(item.PersonId, out var older))
                foreach (var o in older.Where(o => o.IsOpen)) o.Dismiss(SuggestionDismissReasons.Duplicate, null, now);
            open[item.PersonId] = [];

            string kind;
            Guid? caseId = null;
            Guid? department;
            if (active.TryGetValue(item.PersonId, out var c))
            {
                // Категорія вже відповідає зміні: підказці немає що оновлювати.
                if (c.Category == SuggestionChanges.CategoryFor(item.Change)) continue;
                kind = SuggestionKinds.UpdateCategory;
                caseId = c.Id;
                // Область update_category — підрозділ картки (його звіряє veterans-sync), а не поточне місце роботи з Org.
                department = c.DepartmentId;
            }
            else
            {
                kind = item.Change == SuggestionChanges.Demobilized ? SuggestionKinds.OfferSupport : SuggestionKinds.Serving;
                department = placements.TryGetValue(item.PersonId, out var p) && p.Active ? p.DepartmentId : null;
            }
            var s = MilitarySuggestion.Create(item.ChangeId, item.PersonId, kind, item.Change, item.ChangedOn, department, caseId);
            db.Suggestions.Add(s);
            open[item.PersonId] = [s];
            added++;
        }
        return added;
    }
}
