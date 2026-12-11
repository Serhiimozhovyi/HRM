using Hrm.Modules.Veterans.Contracts;
using Hrm.Modules.Veterans.Domain;
using Hrm.Modules.Veterans.Infrastructure;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Hrm.Platform.Work;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Veterans.Application;

/// <summary>Види вхідних дій Veterans (<c>kind</c> у <c>PendingAction</c>).</summary>
public static class VeteranActionKinds
{
    /// <summary>Наступна дія запиту: виконавець-користувач або (для текстової ролі) координатор картки; строк ≤ сьогодні + 3 дні.</summary>
    public const string NextAction = "veterans.next-action";

    /// <summary>Зустріч координатора з ветераном у межах <c>veterans.meeting-reminder-days</c>.</summary>
    public const string Meeting = "veterans.meeting";

    /// <summary>Закінчились трудові відносини: перевірте, чи завершувати супровід (картку джоба не закриває).</summary>
    public const string CaseCheck = "veterans.case-check";

    /// <summary>Керівнику супроводу (<c>veterans.case.assign</c> в підрозділі картки): координатор картки не має прав у її підрозділі — передайте картку.</summary>
    public const string CoordinatorOutOfScope = "veterans.coordinator-out-of-scope";

    /// <summary>Відкрита підказка з військового обліку: тим, хто має <c>veterans.suggestion.handle</c> в області підказки (PR 2).</summary>
    public const string Suggestion = "veterans.suggestion";

    /// <summary>Чернетки дописів на погодження: тим, хто має <c>veterans.post.review</c> (PR 3). Один пункт з кількістю, без змісту.</summary>
    public const string PostReview = "veterans.post-review";
}

/// <summary>
/// Вхідні дії супроводу. Дозвіл, область і тогли — як в ендпоінта; керівник, HRBP і кадровик нічого не бачать (без дозволу — порожньо), а наступна дія на текстову роль
/// «Керівник підрозділу» йому нічого не показує (Q-59). Заголовки — лише код і номер, без ПІБ, теми й назви запиту.
/// </summary>
internal sealed class VeteransActionSource(
    VeteransDbContext db, VeteransAccess access, ICurrentUser user, VeteransGate gate, ISettings settings, TimeProvider time) : IPendingActionSource
{
    private const int ActionDays = 3;
    private const int MeetingGraceDays = 7;

    public string Module => "Veterans";

    public async Task<PendingActionPage> ForCurrentUser(int max, CancellationToken ct)
    {
        if (user.UserId is not { } me || max <= 0) return PendingActionPage.Empty;
        var parts = new List<(IEnumerable<PendingAction> Items, int Total, int Overdue)>();
        // Чернетки дописів (PR 3): публічний зміст без ПД, юридичний замок супроводу не потрібен — лише модуль.
        if (user.Has(VeteransPermissionCodes.PostReview) && await gate.IsModuleOn(ct))
        {
            var drafts = await db.Posts.AsNoTracking().CountAsync(p => p.Status == PostStatuses.Draft, ct);
            if (drafts > 0)
                parts.Add(([new PendingAction(VeteranActionKinds.PostReview, Module, VeteranActionKinds.PostReview,
                    $"Чернетки дописів на погодження: {drafts}", "Дописи", null, null, false, "/veterans/posts")], 1, 0));
        }
        if (user.Has(VeteransPermissionCodes.CaseRead) && await gate.IsSupportOn(ct)) await AddSupport(me, max, parts, ct);
        return parts.Count == 0 ? PendingActionPage.Empty : PendingActionOrder.Merge(parts, max);
    }

    private async Task AddSupport(Guid me, int max, List<(IEnumerable<PendingAction> Items, int Total, int Overdue)> parts, CancellationToken ct)
    {
        var scope = await access.Read(ct);
        var today = Kyiv.Today(time);
        var closed = VeteranStages.Closed;
        var open = RequestStatuses.Open.ToList();
        // Власні картки координатора видимі й поза областю (джоба синхронізації могла перенести картку): посилання нагадувань і передачі не ламаються.
        var cases = db.Cases.AsNoTracking().InScope(scope, me).Where(c => c.Stage != closed);

        // Наступні дії: свої (виконавець — я) і ті, де виконавець — текстова роль, а координатор — я.
        var edge = today.AddDays(ActionDays);
        var actions = db.Requests.AsNoTracking().Where(r => open.Contains(r.Status) && r.NextActionText != "" && r.NextActionDueOn != null && r.NextActionDueOn <= edge)
            .Join(cases, r => r.CaseId, c => c.Id, (r, c) => new { Request = r, Case = c })
            .Where(x => x.Request.NextActionAssigneeUserId == me || (x.Request.NextActionAssigneeUserId == null && x.Case.CoordinatorUserId == me));
        var actionTotal = await actions.CountAsync(ct);
        if (actionTotal > 0)
        {
            var overdue = await actions.CountAsync(x => x.Request.NextActionDueOn < today, ct);
            var rows = await actions.OrderBy(x => x.Request.NextActionDueOn).ThenBy(x => x.Request.Number).Take(max)
                .Select(x => new { x.Request.Id, x.Request.Number, x.Request.CaseId, x.Case.Code, Due = x.Request.NextActionDueOn!.Value }).ToListAsync(ct);
            parts.Add((rows.Select(r => new PendingAction($"{VeteranActionKinds.NextAction}:{r.Id}", Module, VeteranActionKinds.NextAction,
                $"Наступна дія: запит {r.Number}, {VeteranCaseCode.Format(r.Code)}, до {r.Due:yyyy-MM-dd}", "Наступна дія", null, r.Due, r.Due < today, $"/veterans/cases/{r.CaseId}")), actionTotal, overdue));
        }

        // Зустрічі координатора.
        var days = Math.Clamp(await settings.Get(VeteransSettings.MeetingReminderDays, VeteransSettings.DefaultMeetingReminderDays, ct), 0, 60);
        var meetingEdge = today.AddDays(days);
        var meetingFrom = today.AddDays(-MeetingGraceDays);
        var meetings = cases.Where(c => c.CoordinatorUserId == me && c.NextMeetingOn != null && c.NextMeetingOn <= meetingEdge && c.NextMeetingOn >= meetingFrom);
        var meetingTotal = await meetings.CountAsync(ct);
        if (meetingTotal > 0)
        {
            var overdue = await meetings.CountAsync(c => c.NextMeetingOn < today, ct);
            var rows = await meetings.OrderBy(c => c.NextMeetingOn).ThenBy(c => c.Code).Take(max).Select(c => new { c.Id, c.Code, On = c.NextMeetingOn!.Value }).ToListAsync(ct);
            parts.Add((rows.Select(r => new PendingAction($"{VeteranActionKinds.Meeting}:{r.Id}", Module, VeteranActionKinds.Meeting,
                $"Зустріч: {VeteranCaseCode.Format(r.Code)}, {r.On:yyyy-MM-dd}", "Зустріч", null, r.On, r.On < today, $"/veterans/cases/{r.Id}")), meetingTotal, overdue));
        }

        // Трудові відносини закінчились: перевірити, чи завершувати супровід.
        var checks = cases.Where(c => c.CoordinatorUserId == me && c.EmploymentEndedOn != null);
        var checkTotal = await checks.CountAsync(ct);
        if (checkTotal > 0)
        {
            var rows = await checks.OrderBy(c => c.Code).Take(max).Select(c => new { c.Id, c.Code }).ToListAsync(ct);
            parts.Add((rows.Select(r => new PendingAction($"{VeteranActionKinds.CaseCheck}:{r.Id}", Module, VeteranActionKinds.CaseCheck,
                $"Перевірте, чи завершувати супровід: {VeteranCaseCode.Format(r.Code)}", "Перевірка картки", null, null, false, $"/veterans/cases/{r.Id}")), checkTotal, 0));
        }
        // Координатор поза областю картки: керівнику супроводу, який може її передати.
        if (user.Has(VeteransPermissionCodes.CaseAssign))
        {
            var assign = await access.Assign(ct);
            var lost = db.Cases.AsNoTracking().InScope(assign).Where(c => c.Stage != closed && c.CoordinatorOutOfScopeSince != null);
            var lostTotal = await lost.CountAsync(ct);
            if (lostTotal > 0)
            {
                var rows = await lost.OrderBy(c => c.CoordinatorOutOfScopeSince).ThenBy(c => c.Code).Take(max)
                    .Select(c => new { c.Id, c.Code, Since = c.CoordinatorOutOfScopeSince!.Value }).ToListAsync(ct);
                parts.Add((rows.Select(r => new PendingAction($"{VeteranActionKinds.CoordinatorOutOfScope}:{r.Id}", Module, VeteranActionKinds.CoordinatorOutOfScope,
                    $"Координатор поза областю картки: {VeteranCaseCode.Format(r.Code)}, передайте супровід", "Передача супроводу", null, null, false, $"/veterans/cases/{r.Id}")),
                    lostTotal, 0));
            }
        }
        // Відкриті підказки з військового обліку (ADR-0020): заголовок без виду, ПІБ і підрозділу.
        if (user.Has(VeteransPermissionCodes.SuggestionHandle) && await gate.IsMilitaryLinkOn(ct))
        {
            var suggestions = VeteranSuggestionService.InScope(db.Suggestions.AsNoTracking(), await access.Suggestions(ct)).Where(x => x.Status == SuggestionStatuses.Open);
            var suggestionTotal = await suggestions.CountAsync(ct);
            if (suggestionTotal > 0)
            {
                var rows = await suggestions.OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).Take(max).Select(x => x.Id).ToListAsync(ct);
                parts.Add((rows.Select(id => new PendingAction($"{VeteranActionKinds.Suggestion}:{id}", Module, VeteranActionKinds.Suggestion,
                    "Підказка з військового обліку: перегляньте й вирішіть", "Підказка", null, null, false, "/veterans/suggestions")), suggestionTotal, 0));
            }
        }
    }
}

/// <summary>Дані для повідомлень: лише код картки й номер запиту (без ПІБ, теми, назви й категорії).</summary>
internal sealed class VeteranNoticeDirectory(VeteransDbContext db, VeteransApproval approval) : IVeteranNoticeDirectory
{
    public bool IsSupportApproved => approval.Approved;

    public async Task<VeteranNotice?> GetNotice(Guid caseId, Guid? requestId, CancellationToken ct = default)
    {
        var c = await db.Cases.AsNoTracking().Where(x => x.Id == caseId)
            .Select(x => new { x.Id, x.Code, x.Stage, x.Version, x.NextMeetingOn, x.CoordinatorUserId }).FirstOrDefaultAsync(ct);
        if (c is null) return null;
        var r = requestId is { } id
            ? await db.Requests.AsNoTracking().Where(x => x.Id == id && x.CaseId == caseId).Select(x => new { x.Id, x.Number, x.Status, x.NextActionDueOn }).FirstOrDefaultAsync(ct)
            : null;
        return new VeteranNotice(c.Id, c.Code, c.Stage != VeteranStages.Closed, c.Version, r?.Id, r?.Number, r is not null && VeteranRules.IsOpen(r.Status), r?.NextActionDueOn, c.NextMeetingOn,
            c.CoordinatorUserId);
    }
}
