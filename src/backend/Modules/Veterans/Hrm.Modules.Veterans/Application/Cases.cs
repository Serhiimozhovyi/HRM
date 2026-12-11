using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Veterans.Contracts;
using Hrm.Modules.Veterans.Domain;
using Hrm.Modules.Veterans.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Hrm.Modules.Veterans.Application;

internal static class VeteranDb
{
    public static bool IsUnique(Exception ex) => ex is DbUpdateException { InnerException: PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } };
}

/// <summary>
/// Картки супроводу: пошук особи, список, картка, створення, зміна, передача, закриття, історія, нотатки. Порядок кожної дії: права й область (чуже чи відсутнє — однаковий 404)
/// → запис у журнал доступу (fail-closed, до розшифрування) → перевірки стану → зміна.
/// </summary>
internal sealed class VeteranCaseService(
    VeteransDbContext db, VeteransAccess access, VeteranViews views, VeteranHistory history, VeteranCrypto crypto, IAccessLog accessLog, VeteranAccessJournal journal,
    IEmployeeDirectory directory, IEmploymentFacts facts, IAccessDirectory users, VeteranCursor cursors, ISettings settings, TimeProvider time)
{
    private const int PageSize = 25;
    private const int MaxPage = 100;
    private const int HistoryPage = 50;
    private static readonly string[] Views = ["mine", "attention", "closed", "all"];
    private const string EntityType = VeteranAccessJournal.CaseEntity;
    private const int SearchLimit = 20;

    // ---- Довідник ----

    public static VeteranReferenceDto Reference() => new(
        Names(VeteranCategories.All, new() { ["serving"] = "Служить", ["demobilized"] = "Демобілізований", ["veteran"] = "Має статус ветерана" }),
        Names(VeteranStages.All, new() { ["intake"] = "Прийом звернення", ["active"] = "Супровід", ["adaptation"] = "Адаптація", ["closed"] = "Закрито" }),
        Names(RequestTopics.All, new()
        {
            ["workplace"] = "Облаштування робочого місця", ["schedule"] = "Графік, відпустки", ["legal"] = "Юридична допомога", ["benefits"] = "Пільги й виплати",
            ["rehabilitation"] = "Лікування й реабілітація", ["psych_referral"] = "Направлення до психолога", ["education"] = "Навчання", ["employment"] = "Переведення, працевлаштування",
            ["documents"] = "Статус, посвідчення", ["other"] = "Інше"
        }),
        Names(RequestStatuses.All, new() { ["new"] = "Нове", ["in_progress"] = "У роботі", ["waiting"] = "Очікує", ["done"] = "Виконано", ["cancelled"] = "Скасовано" }),
        Names(RequestOutcomes.All, new() { ["resolved"] = "Вирішено", ["not_resolved"] = "Не вирішено", ["withdrawn"] = "Знято" }),
        Names(VeteranCloseReasons.All, new() { ["goals_met"] = "Цілей досягнуто", ["declined"] = "Відмова від супроводу", ["left_company"] = "Залишив компанію", ["other"] = "Інше" }),
        Names(VeteranContactChannels.All, new() { ["in_person"] = "Особисто", ["phone"] = "Телефон", ["email"] = "Email", ["telegram"] = "Telegram", ["inapp"] = "У застосунку" }),
        Names(PostAudiences.All, new() { ["serving"] = "Ті, хто служить, і родини", ["veterans"] = "Ветерани й демобілізовані", ["both"] = "Усі" }),
        Names(PostCategories.All, PostCategories.Names.ToDictionary()),
        Names(PostStatuses.All, new() { ["draft"] = "Чернетка", ["approved"] = "Погоджено", ["published"] = "Опубліковано", ["rejected"] = "Відхилено" }),
        Names(PostChannels.All, new() { ["telegram"] = "Telegram", ["email"] = "Email", ["inapp"] = "У застосунку" }));

    private static IReadOnlyList<VeteranCodeNameDto> Names(IReadOnlyList<string> codes, Dictionary<string, string> names) =>
        codes.Select(c => new VeteranCodeNameDto(c, names[c])).ToList();

    // ---- Пошук особи ----

    /// <summary>
    /// Пошук за ПІБ показує імена, тому потребує й <c>veterans.case.reveal</c> (інакше 403): область — перетин <c>case.write</c> і <c>case.reveal</c>, фільтр області
    /// й ліміт — в Org одним запитом (<see cref="IEmployeeDirectory.SearchInDepartments"/>). <c>hasActiveCase</c> = true лише для картки, яку користувач сам бачить з
    /// <c>case.reveal</c> (або веде); інакше false. Перед відповіддю — рядок <c>veteran_person_search</c> / <c>list</c> в журналі доступу (id осіб і кількість, без рядка
    /// пошуку), fail-closed.
    /// </summary>
    public async Task<IReadOnlyList<VeteranPersonOptionDto>> SearchPeople(VeteranPeopleSearchRequest body, CancellationToken ct)
    {
        var write = await access.Write(ct);
        if (!access.Has(VeteransPermissionCodes.CaseReveal)) throw new ForbiddenException();
        var reveal = await access.Reveal(ct);
        var scope = VeteransAccess.Intersect(write, reveal);
        var q = (body.Q ?? "").Trim();
        if (q.Length < 3) throw VeteranRules.Invalid("Введіть щонайменше 3 символи.");
        // Порожня область дає порожній результат уже в Org (порожній перелік підрозділів).
        var hits = await directory.SearchInDepartments(q, scope.Unrestricted ? null : scope.DepartmentIds, Kyiv.Today(time), SearchLimit, ct);
        var ids = hits.Select(h => h.PersonId).ToList();
        var me = access.Me;
        var active = await db.Cases.AsNoTracking().Where(c => ids.Contains(c.PersonId) && c.Stage != VeteranStages.Closed)
            .Select(c => new { c.PersonId, c.DepartmentId, c.CoordinatorUserId }).ToListAsync(ct);
        var read = await access.Read(ct);
        var visible = active.Where(c => c.CoordinatorUserId == me || (reveal.Allows(c.DepartmentId) && read.Allows(c.DepartmentId))).Select(c => c.PersonId).ToHashSet();
        // Fail-closed: імена віддаються лише після запису; рядок пошуку в журнал не йде.
        await accessLog.RecordMany(PersonSearchEntity, ids.Count == 0 ? [Guid.Empty] : ids, AccessActions.List, $"count={ids.Count}", ct);
        return hits.Select(h => new VeteranPersonOptionDto(h.PersonId, h.FullName, h.DepartmentName, h.PositionName, visible.Contains(h.PersonId))).ToList();
    }

    public const string PersonSearchEntity = "veteran_person_search";

    // ---- Список ----

    private sealed record ListCursor(DateOnly? Due, long Code);

    public async Task<VeteranCaseListResult> List(string? view, string? stage, string? category, Guid? coordinatorId, string? q, string? cursor, int? limit, CancellationToken ct)
    {
        var scope = await access.Read(ct);
        view = string.IsNullOrWhiteSpace(view) ? "mine" : view.Trim();
        if (!Views.Contains(view)) throw VeteranRules.Invalid("Невідомий вигляд списку.");
        if (!string.IsNullOrWhiteSpace(stage)) VeteranRules.OneOf(stage, VeteranStages.All, "Етап");
        if (!string.IsNullOrWhiteSpace(category)) VeteranRules.OneOf(category, VeteranCategories.All, "Категорія");
        var take = Math.Clamp(limit ?? PageSize, 1, MaxPage);
        var today = Kyiv.Today(time);
        var meetingEdge = today.AddDays(Math.Clamp(await settings.Get(VeteransSettings.MeetingReminderDays, VeteransSettings.DefaultMeetingReminderDays, ct), 0, 60));
        var me = access.Me;
        var open = RequestStatuses.Open.ToList();
        var closed = VeteranStages.Closed;

        var cases = db.Cases.AsNoTracking().InScope(scope, me);
        cases = view switch
        {
            "mine" => cases.Where(c => c.Stage != closed && (c.CoordinatorUserId == me
                || db.Requests.Any(r => r.CaseId == c.Id && open.Contains(r.Status) && r.NextActionAssigneeUserId == me))),
            "attention" => cases.Where(c => c.Stage != closed && (c.EmploymentEndedOn != null || (c.NextMeetingOn != null && c.NextMeetingOn <= meetingEdge)
                || db.Requests.Any(r => r.CaseId == c.Id && open.Contains(r.Status)
                    && ((r.NextActionDueOn != null && r.NextActionDueOn <= today) || (r.Status == RequestStatuses.New && r.NextActionText == ""))))),
            "closed" => cases.Where(c => c.Stage == closed),
            _ => cases
        };
        if (!string.IsNullOrWhiteSpace(stage)) { var s = stage.Trim(); cases = cases.Where(c => c.Stage == s); }
        if (!string.IsNullOrWhiteSpace(category)) { var s = category.Trim(); cases = cases.Where(c => c.Category == s); }
        if (coordinatorId is { } coordinator) cases = cases.Where(c => c.CoordinatorUserId == coordinator);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var code = VeteranRules.ParseCode(q);
            cases = code is { } n ? cases.Where(c => c.Code == n) : cases.Where(_ => false);
        }

        var total = await cases.CountAsync(ct);
        var keyed = cases.Select(c => new
        {
            Case = c,
            Due = db.Requests.Where(r => r.CaseId == c.Id && open.Contains(r.Status) && r.NextActionDueOn != null).Min(r => r.NextActionDueOn)
        });
        if (cursors.Unprotect<ListCursor>(cursor) is { } after)
        {
            var due = after.Due;
            var code = after.Code;
            keyed = due is { } d
                ? keyed.Where(x => x.Due == null || x.Due > d || (x.Due == d && x.Case.Code > code))
                : keyed.Where(x => x.Due == null && x.Case.Code > code);
        }
        var rows = await keyed.OrderBy(x => x.Due == null).ThenBy(x => x.Due).ThenBy(x => x.Case.Code).Take(take + 1).ToListAsync(ct);
        var more = rows.Count > take;
        rows = rows.Take(take).ToList();
        var next = more ? cursors.Protect(new ListCursor(rows[^1].Due, rows[^1].Case.Code)) : null;

        // Fail-closed: рядок журналу (по одному на картку сторінки) зберігається до розшифрування; q у журнал не потрапляє (лише ознака).
        var details = $"view={view};stage={stage?.Trim() ?? "-"};category={category?.Trim() ?? "-"};coordinator={(coordinatorId is null ? "-" : "set")};q={(string.IsNullOrWhiteSpace(q) ? "-" : "set")};" +
                      $"cursor={(cursor is null ? "-" : "set")};count={rows.Count};total={total}";
        await accessLog.RecordMany(EntityType, rows.Count == 0 ? [Guid.Empty] : rows.Select(r => r.Case.Id).ToList(), AccessActions.List, details, ct);
        return new VeteranCaseListResult(await views.Rows(rows.Select(r => r.Case).ToList(), ct), next, total);
    }

    // ---- Картка ----

    private async Task<VeteranCase> Find(Guid id, DepartmentScope scope, CancellationToken ct, bool track = true)
    {
        var q = db.Cases.InScope(scope, access.Me);
        if (!track) q = q.AsNoTracking();
        return await q.FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw VeteransAccess.CaseNotFound();
    }

    public async Task<VeteranCaseDto> Get(Guid id, CancellationToken ct)
    {
        var c = await Find(id, await access.Read(ct), ct, track: false);
        await journal.View(c.Id, ct);
        return await views.Card(c, ct);
    }

    public async Task<VeteranCasePersonDto> ReadPerson(Guid id, CancellationToken ct)
    {
        var c = await Find(id, await access.Reveal(ct), ct, track: false);
        // Fail-closed: view_person записано до того, як ім'я прочитано з Org.
        await accessLog.Record(EntityType, c.Id, AccessActions.ViewPerson, ct);
        var card = await directory.GetCard(c.PersonId, ct);
        var contact = (await directory.GetContacts([c.PersonId], ct)).FirstOrDefault();
        var email = crypto.DeliveryEmail(c);
        return new VeteranCasePersonDto(card?.FullName ?? "—", card?.DepartmentName, card?.PositionName, contact?.Email, email.Length == 0 ? null : email);
    }

    // ---- Створення ----

    public Task<VeteranCaseDto> Create(VeteranCaseCreateRequest body, CancellationToken ct) => Create(body, VeteranCaseSources.Manual, null, ct);

    /// <summary>
    /// Створення картки. <paramref name="beforeSave"/> змінює інші відстежувані сутності (прийнята підказка) у тій самій транзакції, що й нова картка;
    /// <paramref name="source"/> — <c>manual</c> або <c>military_suggestion</c>.
    /// </summary>
    internal async Task<VeteranCaseDto> Create(VeteranCaseCreateRequest body, string source, Action<VeteranCase>? beforeSave, CancellationToken ct)
    {
        var scope = await access.Write(ct);
        var me = access.Me;
        var today = Kyiv.Today(time);

        var category = VeteranRules.OneOf(body.Category, VeteranCategories.All, "Категорія");
        var contact = VeteranRules.OneOf(body.PreferredContact, VeteranContactChannels.All, "Канал контакту");
        var stage = string.IsNullOrWhiteSpace(body.Stage) ? VeteranStages.Intake : VeteranRules.OneOf(body.Stage, VeteranStages.Open, "Етап");
        if (body.ConsentGivenOn > today) throw VeteranRules.Invalid("Дата згоди не може бути в майбутньому.");
        if (body.NextMeetingOn is { } meeting && meeting < today) throw VeteranRules.Invalid("Дата зустрічі не може бути в минулому.");
        var email = ValidEmail(body.DeliveryEmail);

        // Особа поза областю й відсутня — однаковий 404.
        if (await directory.GetCard(body.PersonId, ct) is null) throw VeteransAccess.PersonNotFound();
        var placement = (await facts.GetPlacements([body.PersonId], today, ct)).FirstOrDefault();
        var department = placement is { Active: true } ? placement.DepartmentId : null;
        if (!scope.Allows(department)) throw VeteransAccess.PersonNotFound();

        await EnsureNoActiveCase(body.PersonId, ct);

        var coordinator = body.CoordinatorUserId ?? me;
        if (coordinator != me)
        {
            if (!(await access.Assign(ct)).Allows(department)) throw new ForbiddenException();
            await EnsureCoordinator(coordinator, department, ct);
        }

        var id = Guid.CreateVersion7();
        // Fail-closed: картка у відповіді — перегляд; без запису в журнал нічого не створюється (503).
        await journal.View(id, ct);
        var c = VeteranCase.Create(id, body.PersonId, department, category, stage, coordinator, today, body.ConsentGivenOn, contact, body.NextMeetingOn, body.SubscribePosts ?? false,
            crypto.DeliveryEmail(id, email), source);
        c.StampSubscription(time.GetUtcNow());
        db.Cases.Add(c);
        beforeSave?.Invoke(c);
        history.Add(id, null, me, CaseEventKinds.Opened,
        [
            VeteranHistory.Change("category", null, category), VeteranHistory.Change("stage", null, stage), VeteranHistory.Change("coordinator", null, coordinator.ToString()),
            VeteranHistory.Change("consentGivenOn", null, body.ConsentGivenOn)
        ]);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (VeteranDb.IsUnique(ex))
        {
            db.ChangeTracker.Clear();
            await EnsureNoActiveCase(body.PersonId, ct);
            throw;
        }
        return await views.Card(c, ct);
    }

    /// <summary>
    /// 409 <c>veteran_case_exists</c>. <c>existingCaseId</c> пов'язує особу (обрану за ПІБ) з карткою, тому його отримує лише той, хто бачить цю картку з
    /// <c>case.read</c> і <c>case.reveal</c> у її підрозділі (або сам її веде), і лише після рядка <c>view</c> в журналі доступу.
    /// </summary>
    private async Task EnsureNoActiveCase(Guid personId, CancellationToken ct)
    {
        var existing = await db.Cases.AsNoTracking().Where(c => c.PersonId == personId && c.Stage != VeteranStages.Closed)
            .Select(c => new { c.Id, c.DepartmentId, c.CoordinatorUserId }).FirstOrDefaultAsync(ct);
        if (existing is null) return;
        var visible = existing.CoordinatorUserId == access.Me
                      || (access.Has(VeteransPermissionCodes.CaseReveal) && (await access.Reveal(ct)).Allows(existing.DepartmentId) && (await access.Read(ct)).Allows(existing.DepartmentId));
        if (visible) await journal.View(existing.Id, ct);
        throw new AppException("veteran_case_exists", "Активна картка на цю особу вже є.", 409,
            visible ? new Dictionary<string, object?> { ["existingCaseId"] = existing.Id } : null);
    }

    private static string? ValidEmail(string? email)
    {
        var e = email?.Trim();
        if (string.IsNullOrEmpty(e)) return null;
        return VeteranRules.LooksLikeEmail(e) ? e : throw VeteranRules.Invalid("Email для розсилки має неправильний формат.");
    }

    /// <summary>Координатор — користувач з <c>veterans.case.write</c> в області картки (картка без підрозділу — лише область «все»).</summary>
    internal async Task EnsureCoordinator(Guid userId, Guid? department, CancellationToken ct)
    {
        var candidates = department is { } d ? await users.FindUsersByPermission(VeteransPermissionCodes.CaseWrite, d, ct) : await users.FindUsersByPermissionInAllScope(VeteransPermissionCodes.CaseWrite, ct);
        if (candidates.All(u => u.UserId != userId))
            throw new AppException("veteran_coordinator_invalid", "Координатор не має прав на цю картку.", 422);
    }

    // ---- Зміна ----

    /// <param name="beforeSave">
    /// Зміна інших відстежуваних сутностей у тій самій транзакції (прийнята підказка <c>update_category</c>), навіть якщо картка не змінилась; другий аргумент —
    /// чи змінилась картка.
    /// </param>
    public async Task<VeteranCaseDto> Update(Guid id, VeteranCaseUpdateRequest body, CancellationToken ct, Action<VeteranCase, bool>? beforeSave = null)
    {
        var c = await Find(id, await access.Write(ct), ct);
        await journal.View(c.Id, ct);
        c.EnsureVersion(body.Version);
        c.EnsureOpen();
        var today = Kyiv.Today(time);
        if (body.ClearMeeting == true && body.NextMeetingOn is not null) throw VeteranRules.Invalid("Вкажіть або нову дату зустрічі, або clearMeeting, а не обидва.");

        var category = body.Category is null ? c.Category : VeteranRules.OneOf(body.Category, VeteranCategories.All, "Категорія");
        var stage = body.Stage is null ? c.Stage : VeteranRules.OneOf(body.Stage, VeteranStages.Open, "Етап");
        var contact = body.PreferredContact is null ? c.PreferredContact : VeteranRules.OneOf(body.PreferredContact, VeteranContactChannels.All, "Канал контакту");
        var consent = body.ConsentGivenOn ?? c.ConsentGivenOn;
        if (consent > today) throw VeteranRules.Invalid("Дата згоди не може бути в майбутньому.");
        // Відсутнє поле — без змін; стерти дату — лише явним clearMeeting: true.
        var meeting = body.ClearMeeting == true ? null : body.NextMeetingOn ?? c.NextMeetingOn;
        if (meeting is { } m && m != c.NextMeetingOn && m < today) throw VeteranRules.Invalid("Дата зустрічі не може бути в минулому.");
        var subscribe = body.SubscribePosts ?? c.SubscribePosts;
        var oldEmail = crypto.DeliveryEmail(c);
        var newEmail = body.DeliveryEmail is null ? oldEmail : ValidEmail(body.DeliveryEmail) ?? "";
        var emailChanged = !string.Equals(oldEmail, newEmail, StringComparison.Ordinal);

        var general = new List<VeteranChangeDto>();
        if (category != c.Category) general.Add(VeteranHistory.Change("category", c.Category, category));
        if (contact != c.PreferredContact) general.Add(VeteranHistory.Change("preferredContact", c.PreferredContact, contact));
        if (consent != c.ConsentGivenOn) general.Add(VeteranHistory.Change("consentGivenOn", c.ConsentGivenOn, consent));
        if (subscribe != c.SubscribePosts) general.Add(VeteranHistory.Change("subscribePosts", c.SubscribePosts.ToString().ToLowerInvariant(), subscribe.ToString().ToLowerInvariant()));
        if (emailChanged) general.Add(VeteranHistory.Changed("deliveryEmail"));
        var stageChanged = stage != c.Stage;
        var meetingChanged = meeting != c.NextMeetingOn;
        if (general.Count == 0 && !stageChanged && !meetingChanged)
        {
            if (beforeSave is not null)
            {
                beforeSave(c, false);
                await db.SaveChangesAsync(ct);
            }
            return await views.Card(c, ct);
        }

        var actor = access.Me;
        if (general.Count > 0) history.Add(c.Id, null, actor, CaseEventKinds.Updated, general);
        if (stageChanged) history.Add(c.Id, null, actor, CaseEventKinds.StageChanged, [VeteranHistory.Change("stage", c.Stage, stage)]);
        if (meetingChanged) history.Add(c.Id, null, actor, CaseEventKinds.MeetingSet, [VeteranHistory.Change("nextMeetingOn", c.NextMeetingOn, meeting)]);
        c.Edit(category, stage, contact, meeting, subscribe, emailChanged ? crypto.DeliveryEmail(c.Id, newEmail) : c.DeliveryEmail, consent);
        c.StampSubscription(time.GetUtcNow());
        c.Bump();
        beforeSave?.Invoke(c, true);
        await SaveVersioned(c, ct);
        return await views.Card(c, ct);
    }

    /// <summary>
    /// Паралельна зміна картки (xmin) між читанням і записом — той самий 409, що й застаріла версія. Конфлікт іншої сутності тієї самої транзакції (підказка, яку
    /// паралельно відхилили чи закрила джоба) не видається за конфлікт картки: виняток іде далі, і викликач відповідає своїм кодом.
    /// </summary>
    private async Task SaveVersioned(VeteranCase c, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException ex) when (ex.Entries.All(e => e.Entity is VeteranCase))
        {
            db.ChangeTracker.Clear();
            var current = await db.Cases.AsNoTracking().FirstOrDefaultAsync(x => x.Id == c.Id, ct) ?? throw VeteransAccess.CaseNotFound();
            current.EnsureVersion(c.Version - 1);
            throw new AppException("veteran_case_version_conflict", "Картку вже змінили: оновіть її й повторіть дію.", 409,
                new Dictionary<string, object?> { ["version"] = current.Version, ["changedAt"] = current.UpdatedAt ?? current.CreatedAt });
        }
    }

    // ---- Передача, закриття, повторне відкриття ----

    public async Task<VeteranCaseDto> HandOver(Guid id, VeteranCaseHandOverRequest body, CancellationToken ct)
    {
        var c = await Find(id, await access.Write(ct), ct);
        var me = access.Me;
        // Свою картку передає будь-який координатор, чужу — лише з veterans.case.assign в області картки.
        if (c.CoordinatorUserId != me && !(await access.Assign(ct)).Allows(c.DepartmentId)) throw new ForbiddenException();
        await journal.View(c.Id, ct);
        c.EnsureVersion(body.Version);
        c.EnsureOpen();
        if (body.ToUserId == c.CoordinatorUserId) throw new AppException("veteran_coordinator_invalid", "Картка вже веде цей координатор.", 422);
        await EnsureCoordinator(body.ToUserId, c.DepartmentId, ct);
        var note = body.Note?.Trim();
        if (note is { Length: > VeteranRules.NoteMax }) throw VeteranRules.Invalid($"Примітка: не більше {VeteranRules.NoteMax} символів.");

        var from = c.CoordinatorUserId;
        // Наступні дії, призначені попередньому координатору, переходять до нового.
        var moved = 0;
        foreach (var r in await db.Requests.Where(r => r.CaseId == c.Id && r.NextActionAssigneeUserId == from).ToListAsync(ct))
            if (r.ReassignAssignee(from, body.ToUserId))
            {
                r.Bump();
                moved++;
            }
        c.HandOver(body.ToUserId);
        history.Add(c.Id, null, me, CaseEventKinds.HandedOver,
            [VeteranHistory.Change("coordinator", from.ToString(), body.ToUserId.ToString()), VeteranHistory.Change("reassignedActions", null, moved.ToString())],
            string.IsNullOrEmpty(note) ? null : note);
        await SaveVersioned(c, ct);
        return await views.Card(c, ct);
    }

    public async Task<VeteranCaseDto> Close(Guid id, VeteranCaseCloseRequest body, CancellationToken ct)
    {
        var c = await Find(id, await access.Write(ct), ct);
        await journal.View(c.Id, ct);
        c.EnsureVersion(body.Version);
        c.EnsureOpen();
        var reason = VeteranRules.OneOf(body.Reason, VeteranCloseReasons.All, "Причина закриття");
        if (await db.Requests.AnyAsync(r => r.CaseId == c.Id && RequestStatuses.Open.Contains(r.Status), ct))
            throw new AppException("veteran_case_open_requests", "У картці є відкриті запити: завершіть або скасуйте їх.", 409);
        var was = c.Stage;
        c.Close(reason, Kyiv.Today(time));
        c.Bump();
        history.Add(c.Id, null, access.Me, CaseEventKinds.Closed, [VeteranHistory.Change("stage", was, VeteranStages.Closed), VeteranHistory.Change("closeReason", null, reason)]);
        await SaveVersioned(c, ct);
        return await views.Card(c, ct);
    }

    public async Task<VeteranCaseDto> Reopen(Guid id, VeteranCaseVersionRequest body, CancellationToken ct)
    {
        var c = await Find(id, await access.Write(ct), ct);
        await journal.View(c.Id, ct);
        c.EnsureVersion(body.Version);
        if (!c.IsClosed) throw new AppException("veteran_case_not_closed", "Картку не закрито.", 409);
        await EnsureNoActiveCase(c.PersonId, ct);
        c.Reopen();
        c.Bump();
        history.Add(c.Id, null, access.Me, CaseEventKinds.Reopened, [VeteranHistory.Change("stage", VeteranStages.Closed, c.Stage)]);
        try
        {
            await SaveVersioned(c, ct);
        }
        catch (Exception ex) when (VeteranDb.IsUnique(ex))
        {
            db.ChangeTracker.Clear();
            throw new AppException("veteran_case_exists", "Активна картка на цю особу вже є.", 409);
        }
        return await views.Card(c, ct);
    }

    // ---- Історія й нотатки ----

    private sealed record HistoryCursor(DateTimeOffset At, Guid Id);

    public async Task<VeteranCaseHistoryPage> History(Guid id, string? cursor, CancellationToken ct)
    {
        var c = await Find(id, await access.Read(ct), ct, track: false);
        var after = cursors.Unprotect<HistoryCursor>(cursor);
        await accessLog.Record(EntityType, c.Id, AccessActions.ViewHistory, ct);
        var q = db.Events.AsNoTracking().Where(e => e.CaseId == c.Id);
        if (after is not null) q = q.Where(e => e.At < after.At || (e.At == after.At && e.Id.CompareTo(after.Id) < 0));
        var rows = await q.OrderByDescending(e => e.At).ThenByDescending(e => e.Id).Take(HistoryPage + 1).ToListAsync(ct);
        var more = rows.Count > HistoryPage;
        rows = rows.Take(HistoryPage).ToList();
        var actors = await views.Users(rows.Select(r => r.ActorUserId), ct);
        var next = more ? cursors.Protect(new HistoryCursor(rows[^1].At, rows[^1].Id)) : null;
        return new VeteranCaseHistoryPage(rows.Select(e => EventDto(e, actors)).ToList(), next);
    }

    private VeteranCaseEventDto EventDto(CaseEvent e, IReadOnlyDictionary<Guid, VeteranUserRefDto> actors)
    {
        var data = crypto.OpenEvent(e);
        return new VeteranCaseEventDto(e.Id, e.At, e.Kind, e.ActorUserId is { } a ? VeteranViews.User(actors, a) : null, e.RequestId, data.Changes ?? [], data.Note);
    }

    public async Task<(VeteranCaseEventDto Event, bool Created)> AddNote(Guid id, VeteranCaseNoteRequest body, string? key, CancellationToken ct)
    {
        var c = await Find(id, await access.Write(ct), ct, track: false);
        // Fail-closed і для повтору: нотатка розшифровується лише після рядка view в журналі доступу.
        await journal.View(c.Id, ct);
        var me = access.Me;
        key = VeteranKeys.Of(me, key);
        if (key is not null && await db.Events.AsNoTracking().FirstOrDefaultAsync(e => e.CaseId == id && e.CreatedWithKey == key && e.ActorUserId == me, ct) is { } existing)
            return (EventDto(existing, await views.Users([existing.ActorUserId], ct)), false);
        c.EnsureOpen();
        var text = VeteranRules.Required(body.Text, VeteranRules.NoteMax, "Нотатка");
        if (body.RequestId is { } requestId && !await db.Requests.AnyAsync(r => r.Id == requestId && r.CaseId == id, ct)) throw VeteransAccess.RequestNotFound();
        var e = history.Add(id, body.RequestId, me, CaseEventKinds.Note, null, text, key);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (key is not null && VeteranDb.IsUnique(ex))
        {
            db.ChangeTracker.Clear();
            var saved = await db.Events.AsNoTracking().FirstAsync(x => x.CaseId == id && x.CreatedWithKey == key && x.ActorUserId == me, ct);
            return (EventDto(saved, await views.Users([saved.ActorUserId], ct)), false);
        }
        return (EventDto(e, await views.Users([me], ct)), true);
    }

    /// <summary>
    /// Для фільтра перед платформним повтором (<c>Idempotency-Key</c>): права й область картки (404) і рядок <c>view</c> в журналі доступу, щоб повтор збереженої
    /// відповіді (нотатка, запит) теж ішов після запису. У межах запиту рядок пишеться один раз (<see cref="VeteranAccessJournal"/>).
    /// </summary>
    public async Task EnsureWritableAndLogged(Guid id, CancellationToken ct)
    {
        var c = await Find(id, await access.Write(ct), ct, track: false);
        await journal.View(c.Id, ct);
    }

    // ---- Координатори ----

    public async Task<IReadOnlyList<VeteranCoordinatorDto>> Coordinators(Guid? caseId, CancellationToken ct)
    {
        var scope = await access.Write(ct);
        var candidates = new Dictionary<Guid, UserRef>();
        if (caseId is { } id)
        {
            var c = await Find(id, scope, ct, track: false);
            foreach (var u in c.DepartmentId is { } d ? await users.FindUsersByPermission(VeteransPermissionCodes.CaseWrite, d, ct) : await users.FindUsersByPermissionInAllScope(VeteransPermissionCodes.CaseWrite, ct))
                candidates[u.UserId] = u;
        }
        else
        {
            // Без картки: користувачі з областю «все» й ті, чия область охоплює підрозділи області поточного користувача.
            foreach (var u in await users.FindUsersByPermissionInAllScope(VeteransPermissionCodes.CaseWrite, ct)) candidates[u.UserId] = u;
            if (!scope.Unrestricted)
                foreach (var list in (await users.FindUsersByPermission(VeteransPermissionCodes.CaseWrite, scope.DepartmentIds.ToList(), ct)).Values)
                    foreach (var u in list) candidates[u.UserId] = u;
        }
        if (candidates.Count == 0) return [];
        var ids = candidates.Keys.ToList();
        // Навантаження — лише в області викликача: картки інших підрозділів не рахуються й не розкриваються лічильником.
        var counts = await db.Cases.AsNoTracking().InScope(scope).Where(c => c.Stage != VeteranStages.Closed && ids.Contains(c.CoordinatorUserId))
            .GroupBy(c => c.CoordinatorUserId).Select(g => new { User = g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.User, x => x.Count, ct);
        return candidates.Values.OrderBy(u => u.Name, StringComparer.CurrentCulture).Select(u => new VeteranCoordinatorDto(u.UserId, u.Name, counts.GetValueOrDefault(u.UserId))).ToList();
    }
}
