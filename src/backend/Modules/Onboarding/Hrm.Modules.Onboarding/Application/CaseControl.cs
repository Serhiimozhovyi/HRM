using System.Globalization;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Onboarding.Domain;
using Hrm.Modules.Onboarding.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Onboarding.Application;

/// <summary>
/// Крок, на якому стоїть справа: незакритий пункт із найближчим строком. Пункт на погодженні чекає керівника справи, а без нього — кадровика, тож
/// відповідальний — погоджувач, а не виконавець.
/// </summary>
public sealed record ControlStepDto(
    Guid TaskId, string Title, string Category, string Status, DateOnly? DueDate, bool Overdue, string AssigneeKind, string? AssigneeRole, string? AssigneeName);

/// <summary>Рядок зведення: лише хід справи. Причин звільнення, рекомендацій, коментарів і відповідей анкет тут немає.</summary>
public sealed record ControlRowDto(
    string Process, Guid CaseId, string PersonName, string PositionName, Guid DepartmentId, string DepartmentName, DateOnly? AnchorDate, string Status,
    int Overdue, int Approvals, int DocumentsMissing, bool Settlement, bool Archive, ControlStepDto? Step);

/// <summary>Скільки справ має кожну з проблем (з фільтрами процесу й підрозділу, без фільтра <c>issue</c>). Одна справа може мати кілька проблем.</summary>
public sealed record ControlCountsDto(int All, int Overdue, int Approval, int Documents, int Settlement, int Archive);

public sealed record CaseControlDto(ControlCountsDto Counts, IReadOnlyList<ControlRowDto> Items, string? NextCursor);

public static class ControlIssues
{
    public const string Overdue = "overdue";
    public const string Approval = "approval";
    public const string Documents = "documents";
    public const string Settlement = "settlement";
    public const string Archive = "archive";

    public static readonly IReadOnlyList<string> All = [Overdue, Approval, Documents, Settlement, Archive];
}

public sealed record ListCaseControlQuery(string? Process, string? Issue, Guid? DepartmentId, string? Cursor, int Limit) : IQuery<CaseControlDto>;

/// <summary>
/// «Контроль справ» (TDD «case-control»): справи обох процесів, у яких є проблема. Рядки — в області дозволів <c>*.case.manage</c> (кадровик); власної
/// справи користувач не бачить. Порядок — за найближчим строком, keyset-курсор «строк|id».
/// </summary>
internal sealed class ListCaseControlHandler(
    OnboardingDbContext db, IDataScope scope, IOrgDirectory org, IAccessDirectory directory, IFeatureToggles toggles, ICurrentUser user, TimeProvider time)
    : IQueryHandler<ListCaseControlQuery, CaseControlDto>
{
    /// <summary>Справа без жодного строку — наприкінці списку (не <c>DateOnly.MaxValue</c>: це «infinity» у PostgreSQL).</summary>
    private static readonly DateOnly NoDate = new(9000, 1, 1);

    /// <summary>Спільна для обох процесів проєкція: лише ознаки, без персональних даних; рядки сторінки дочитуються окремо.</summary>
    private sealed class Flags
    {
        public Guid Id { get; init; }
        public bool Exit { get; init; }
        public DateOnly Key { get; init; }
        public int Overdue { get; init; }
        public int Approvals { get; init; }
        public int Documents { get; init; }
        public bool Settlement { get; init; }
        public bool Archive { get; init; }
    }

    public async Task<CaseControlDto> Handle(ListCaseControlQuery query, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(query.Process) && !TemplateProcesses.All.Contains(query.Process))
            throw new AppException("invalid_process", "Процес: onboarding або offboarding.", 400);
        if (!string.IsNullOrEmpty(query.Issue) && !ControlIssues.All.Contains(query.Issue))
            throw new AppException("invalid_issue", "Вид проблеми: overdue, approval, documents, settlement або archive.", 400);
        var limit = Math.Clamp(query.Limit, 1, 100);
        var today = Kyiv.Today(time);
        var departments = query.DepartmentId is { } department ? (await org.GetSubtree(department, ct)).ToList() : null;

        IQueryable<Flags>? source = null;
        if (query.Process is null or "" or TemplateProcesses.Onboarding) source = await Onboarding(departments, today, ct);
        if (query.Process is null or "" or TemplateProcesses.Offboarding && user.Has(OffboardingPermissions.CaseManage)
            && await toggles.IsEnabled(OnboardingFeatureKeys.Offboarding, ct))
        {
            var exits = await Exits(departments, today, ct);
            source = source is null ? exits : source.Concat(exits);
        }
        if (source is null) return new CaseControlDto(new ControlCountsDto(0, 0, 0, 0, 0, 0), [], null);

        source = source.Where(x => x.Overdue > 0 || x.Approvals > 0 || x.Documents > 0 || x.Settlement || x.Archive);
        var counts = (await source.GroupBy(_ => 1).Select(g => new ControlCountsDto(
            g.Count(), g.Count(x => x.Overdue > 0), g.Count(x => x.Approvals > 0), g.Count(x => x.Documents > 0), g.Count(x => x.Settlement),
            g.Count(x => x.Archive))).ToListAsync(ct)).SingleOrDefault() ?? new ControlCountsDto(0, 0, 0, 0, 0, 0);

        var filtered = query.Issue switch
        {
            ControlIssues.Overdue => source.Where(x => x.Overdue > 0),
            ControlIssues.Approval => source.Where(x => x.Approvals > 0),
            ControlIssues.Documents => source.Where(x => x.Documents > 0),
            ControlIssues.Settlement => source.Where(x => x.Settlement),
            ControlIssues.Archive => source.Where(x => x.Archive),
            _ => source
        };
        if (ParseCursor(query.Cursor) is var (key, after))
            filtered = filtered.Where(x => x.Key > key || (x.Key == key && x.Id.CompareTo(after) > 0));

        var rows = await filtered.OrderBy(x => x.Key).ThenBy(x => x.Id).Take(limit + 1).ToListAsync(ct);
        var page = rows.Take(limit).ToList();
        var last = page.LastOrDefault();
        return new CaseControlDto(counts, await Load(page, today, ct),
            rows.Count > limit ? $"{last!.Key.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}|{last.Id}" : null);
    }

    private static (DateOnly Key, Guid Id)? ParseCursor(string? cursor) =>
        cursor?.Split('|') is [var date, var id] && DateOnly.TryParseExact(date, "yyyy-MM-dd", out var key) && Guid.TryParse(id, out var after)
            ? (key, after) : null;

    /// <summary>
    /// Справи прийому: активні, а завершені (зокрема достроково) — лише поки бракує документа. Незакриті пункти завершеної справи вже не прострочення: процес закінчено.
    /// </summary>
    private async Task<IQueryable<Flags>> Onboarding(List<Guid>? departments, DateOnly today, CancellationToken ct)
    {
        var allowed = await scope.DepartmentIds(OnboardingPermissions.CaseManage, ct);
        var me = user.UserId;
        var cases = db.Cases.AsNoTracking().Where(c => c.NewcomerUserId == null || c.NewcomerUserId != me);
        if (!allowed.Unrestricted)
        {
            var ids = allowed.DepartmentIds.ToList();
            cases = cases.Where(c => ids.Contains(c.DepartmentId));
        }
        if (departments is not null) cases = cases.Where(c => departments.Contains(c.DepartmentId));

        var tasks = db.Tasks.AsNoTracking();
        return cases.Where(c => c.Status == CaseStatuses.Preboarding || c.Status == CaseStatuses.Probation || c.Status == CaseStatuses.Extended
                                || c.Status == CaseStatuses.Completed || c.Status == CaseStatuses.Terminated)
            .Select(c => new Flags
            {
                Id = c.Id,
                Exit = false,
                Key = tasks.Where(t => t.CaseId == c.Id && (t.Status == TaskStatuses.Open || t.Status == TaskStatuses.PendingApproval)).Min(t => t.DueDate)
                      ?? c.StartDate ?? NoDate,
                Overdue = c.Status == CaseStatuses.Completed || c.Status == CaseStatuses.Terminated ? 0 : tasks.Count(t => t.CaseId == c.Id && t.Status == TaskStatuses.Open && t.DueDate < today),
                Approvals = c.Status == CaseStatuses.Completed || c.Status == CaseStatuses.Terminated ? 0 : tasks.Count(t => t.CaseId == c.Id && t.Status == TaskStatuses.PendingApproval),
                Documents = tasks.Count(t => t.CaseId == c.Id && t.DocumentRequired && t.Status == TaskStatuses.Done && t.DoneBy != null
                                             && t.FileId == null && !t.PaperOriginal),
                Settlement = false,
                Archive = false
            });
    }

    /// <summary>
    /// Справи звільнення: активні, а закриті — поки документи не передано в особову справу. Непідтверджений розрахунок закритої справи не показуємо:
    /// підтвердити його в ній уже не можна.
    /// </summary>
    private async Task<IQueryable<Flags>> Exits(List<Guid>? departments, DateOnly today, CancellationToken ct)
    {
        var allowed = await scope.DepartmentIds(OffboardingPermissions.CaseManage, ct);
        var me = user.UserId;
        var cases = db.ExitCases.AsNoTracking().Where(c => c.LeaverUserId == null || c.LeaverUserId != me);
        if (!allowed.Unrestricted)
        {
            var ids = allowed.DepartmentIds.ToList();
            cases = cases.Where(c => ids.Contains(c.DepartmentId));
        }
        if (departments is not null) cases = cases.Where(c => departments.Contains(c.DepartmentId));

        var tasks = db.ExitTasks.AsNoTracking();
        return cases.Where(c => c.Status == ExitStatuses.InProgress || c.Status == ExitStatuses.Separated
                                || (c.Status == ExitStatuses.Closed && c.ArchiveAckAt == null))
            .Select(c => new Flags
            {
                Id = c.Id,
                Exit = true,
                Key = tasks.Where(t => t.CaseId == c.Id && (t.Status == TaskStatuses.Open || t.Status == TaskStatuses.PendingApproval)).Min(t => t.DueDate)
                      ?? c.LastDay,
                Overdue = tasks.Count(t => t.CaseId == c.Id && t.Status == TaskStatuses.Open && t.DueDate < today),
                Approvals = tasks.Count(t => t.CaseId == c.Id && t.Status == TaskStatuses.PendingApproval),
                // Після останнього дня незакритий пункт-документ теж бракує: з ним справу не передати (CaseControl.ExitDocumentMissing).
                Documents = tasks.Count(t => t.CaseId == c.Id && t.DocumentRequired && t.FileId == null && !t.PaperOriginal
                                             && ((t.Status == TaskStatuses.Done && t.DoneBy != null)
                                                 || (c.Status != ExitStatuses.InProgress && (t.Status == TaskStatuses.Open || t.Status == TaskStatuses.PendingApproval)))),
                Settlement = c.Status != ExitStatuses.Closed && c.LastDay < today && c.SettlementAckAt == null,
                Archive = c.ArchiveAckAt == null
                          && (c.Status == ExitStatuses.Closed || (c.Status == ExitStatuses.Separated && c.SettlementAckAt != null))
            });
    }

    private async Task<IReadOnlyList<ControlRowDto>> Load(List<Flags> page, DateOnly today, CancellationToken ct)
    {
        var onboardingIds = page.Where(x => !x.Exit).Select(x => x.Id).ToList();
        var exitIds = page.Where(x => x.Exit).Select(x => x.Id).ToList();
        var cases = await db.Cases.AsNoTracking().Where(c => onboardingIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, ct);
        var exits = await db.ExitCases.AsNoTracking().Where(c => exitIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, ct);
        var tasks = new List<ChecklistTask>();
        tasks.AddRange(await db.Tasks.AsNoTracking()
            .Where(t => onboardingIds.Contains(t.CaseId) && (t.Status == TaskStatuses.Open || t.Status == TaskStatuses.PendingApproval)).ToListAsync(ct));
        tasks.AddRange(await db.ExitTasks.AsNoTracking()
            .Where(t => exitIds.Contains(t.CaseId) && (t.Status == TaskStatuses.Open || t.Status == TaskStatuses.PendingApproval)).ToListAsync(ct));
        var byCase = tasks.ToLookup(t => t.CaseId);

        var steps = new Dictionary<Guid, (ChecklistTask Task, (string Kind, string? Role, Guid? UserId) Who)>();
        foreach (var x in page)
        {
            ITaskCase c = x.Exit ? exits[x.Id] : cases[x.Id];
            if (c.IsActive && CaseControl.NextStep(byCase[x.Id]) is { } step) steps[x.Id] = (step, CaseControl.Responsible(step, c.ManagerUserId));
        }
        var users = await UserNames.Load(directory, steps.Values.Select(s => s.Who.UserId), ct);

        ControlStepDto? Step(Guid id) => steps.TryGetValue(id, out var s)
            ? new ControlStepDto(s.Task.Id, s.Task.Title, s.Task.Category, s.Task.Status, s.Task.DueDate, CaseViews.IsOverdue(s.Task, today), s.Who.Kind, s.Who.Role,
                s.Who.UserId is { } u && users.TryGetValue(u, out var name) ? name.Name : null)
            : null;

        return page.Select(x => x.Exit
            ? new ControlRowDto(TemplateProcesses.Offboarding, x.Id, exits[x.Id].LeaverName, exits[x.Id].PositionName, exits[x.Id].DepartmentId,
                exits[x.Id].DepartmentName, exits[x.Id].LastDay, exits[x.Id].Status, x.Overdue, x.Approvals, x.Documents, x.Settlement, x.Archive, Step(x.Id))
            : new ControlRowDto(TemplateProcesses.Onboarding, x.Id, cases[x.Id].NewcomerName, cases[x.Id].PositionName, cases[x.Id].DepartmentId,
                cases[x.Id].DepartmentName, cases[x.Id].StartDate, cases[x.Id].Status, x.Overdue, x.Approvals, x.Documents, x.Settlement, x.Archive, Step(x.Id)))
            .ToList();
    }
}
