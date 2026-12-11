using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Onboarding.Domain;
using Hrm.Modules.Onboarding.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Onboarding.Application;

/// <summary>Налаштування звільнення (Settings, ADR-0006); значення за замовчуванням у коді дублюються міграцією. Нагадування беруть <c>onboarding.*</c>.</summary>
public static class OffboardingSettings
{
    public const string DeactivateAt = "offboarding.deactivate-at";
    public const string DefaultDeactivateAt = "00:15";
    public const string AnalyticsMinGroup = "offboarding.analytics-min-group";
    public const int DefaultAnalyticsMinGroup = 5;
    /// <summary>Нижня межа порогу малих груп: менше 5 не можна, що б не лежало в Settings.</summary>
    public const int MinGroupFloor = 5;
    public const string InterviewRetentionDays = "offboarding.interview-retention-days";
    public const int DefaultInterviewRetentionDays = 1095;
    /// <summary>Нижня межа зберігання відповідей анкет (Q-69: 3 роки). Ключ змінює лише міграція, а читання не опускається нижче межі.</summary>
    public const int InterviewRetentionFloorDays = 1095;
    public const string CancelledRetentionDays = "offboarding.cancelled-retention-days";
    public const int DefaultCancelledRetentionDays = 180;
    /// <summary>Нижня межа зберігання скасованих справ (Q-69: 180 днів).</summary>
    public const int CancelledRetentionFloorDays = 180;
    public const string RehireCommentRequiredOnNo = "offboarding.rehire-comment-required-on-no";
    public const bool DefaultRehireCommentRequiredOnNo = true;
    /// <summary>Мінімальний інтервал між ручними нагадуваннями виконавцям однієї справи, годин (межі 1–72).</summary>
    public const string RemindCooldownHours = "offboarding.remind-cooldown-hours";
    public const int DefaultRemindCooldownHours = 4;
    public const int RemindCooldownMinHours = 1;
    public const int RemindCooldownMaxHours = 72;

    public static async Task<int> ReadRemindCooldownHours(ISettings settings, CancellationToken ct) =>
        Math.Clamp(await settings.Get(RemindCooldownHours, DefaultRemindCooldownHours, ct), RemindCooldownMinHours, RemindCooldownMaxHours);

    /// <summary>Строки ретенції необоротні (знеособлення, стирання відповідей): значення з Settings нижче політики піднімаються до неї.</summary>
    public static async Task<int> ReadInterviewRetentionDays(ISettings settings, CancellationToken ct) =>
        Math.Max(InterviewRetentionFloorDays, await settings.Get(InterviewRetentionDays, DefaultInterviewRetentionDays, ct));

    public static async Task<int> ReadCancelledRetentionDays(ISettings settings, CancellationToken ct) =>
        Math.Max(CancelledRetentionFloorDays, await settings.Get(CancelledRetentionDays, DefaultCancelledRetentionDays, ct));

    /// <summary>Час доби (Київ), з якого наступного дня після останнього справа переходить у <c>separated</c>.</summary>
    public static async Task<TimeOnly> ReadDeactivateAt(ISettings settings, CancellationToken ct)
    {
        var raw = await settings.Get(DeactivateAt, DefaultDeactivateAt, ct);
        return TimeOnly.TryParseExact(raw?.Trim(), "HH:mm", out var parsed) ? parsed : new TimeOnly(0, 15);
    }

    public static async Task<int> ReadMinGroup(ISettings settings, CancellationToken ct) =>
        Math.Max(MinGroupFloor, await settings.Get(AnalyticsMinGroup, DefaultAnalyticsMinGroup, ct));
}

/// <summary>
/// Область справ звільнення (TDD, «Права й області»): справа видима через підрозділ дозволу або, для області own, якщо я її керівник;
/// картку відкриває ще керівник справи. Чужа справа не відрізняється від неіснуючої: 404. Працівник, що звільняється, не діє щодо власної
/// справи як кадровик, керівник, HRBP чи погоджувач (лише «Мій вихід»: власні пункти й власна анкета).
/// </summary>
internal sealed class ExitAccess(OnboardingDbContext db, IDataScope scope, ICurrentUser user)
{
    public static NotFoundException NotFound() => new("exit_case_not_found", "Справу звільнення не знайдено.");

    public Guid Me => user.UserId ?? throw new ForbiddenException();

    public bool IsLeaver(ExitCase c) => user.UserId is { } me && c.LeaverUserId == me;
    public bool IsManager(ExitCase c) => user.UserId is { } me && c.ManagerUserId == me;

    private async Task<bool> InDepartmentScope(ExitCase c, string permission, CancellationToken ct) =>
        user.Has(permission) && (await scope.DepartmentIds(permission, ct)).Allows(c.DepartmentId);

    /// <summary>Справа в області дозволу: підрозділ або, для own, справа, де я керівник.</summary>
    public async Task<bool> InScope(ExitCase c, string permission, CancellationToken ct)
    {
        if (!user.Has(permission)) return false;
        var allowed = await scope.DepartmentIds(permission, ct);
        return allowed.Allows(c.DepartmentId) || (allowed.Own && IsManager(c));
    }

    public async Task<bool> CanSee(ExitCase c, CancellationToken ct) =>
        !IsLeaver(c) && ((IsManager(c) && user.Has(OffboardingPermissions.CaseRead)) || await InScope(c, OffboardingPermissions.CaseRead, ct));

    public async Task<ExitCase> Load(Guid id, CancellationToken ct)
    {
        var c = await db.ExitCases.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null || !await CanSee(c, ct)) throw NotFound();
        return c;
    }

    public async Task<IQueryable<ExitCase>> Visible(CancellationToken ct)
    {
        var allowed = await scope.DepartmentIds(OffboardingPermissions.CaseRead, ct);
        var me = user.UserId;
        IQueryable<ExitCase> query = db.ExitCases;
        // Власна справа працівника в кадровому списку не показується навіть тоді, коли в нього є кадрова роль.
        query = query.Where(c => c.LeaverUserId == null || c.LeaverUserId != me);
        if (allowed.Unrestricted) return query;
        var ids = allowed.DepartmentIds.ToList();
        var own = allowed.Own ? me : null;
        return query.Where(c => ids.Contains(c.DepartmentId) || (own != null && c.ManagerUserId == own));
    }

    /// <summary>Кадровик справи: <c>offboarding.case.manage</c> і його область на підрозділ справи; працівник власної справи — ні.</summary>
    public async Task<bool> CanManage(ExitCase c, CancellationToken ct) =>
        !IsLeaver(c) && await InDepartmentScope(c, OffboardingPermissions.CaseManage, ct);

    public async Task<ExitCase> LoadForManage(Guid id, CancellationToken ct)
    {
        var c = await db.ExitCases.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null || !await CanManage(c, ct)) throw NotFound();
        return c;
    }

    /// <summary>Редагування обхідного листа: керівник справи або кадровик.</summary>
    public async Task<bool> CanEditPlan(ExitCase c, CancellationToken ct) => !IsLeaver(c) && (IsManager(c) || await CanManage(c, ct));

    /// <summary>Підтвердження керівника й погодження пунктів: керівник справи; без керівника — кадровик справи.</summary>
    public async Task<bool> CanApprove(ExitCase c, CancellationToken ct) =>
        !IsLeaver(c) && (IsManager(c) || (c.ManagerUserId is null && await CanManage(c, ct)));

    /// <summary>Код і коментар причини, коментар повторного найму: лише <c>offboarding.reason.read</c> в області підрозділу.</summary>
    public async Task<bool> CanReadReason(ExitCase c, CancellationToken ct) =>
        !IsLeaver(c) && await InDepartmentScope(c, OffboardingPermissions.ReasonRead, ct);

    /// <summary>Індивідуальні відповіді анкет: лише HRBP підрозділу (<c>offboarding.interview.read</c>); керівник їх не бачить.</summary>
    public async Task<bool> CanReadInterview(ExitCase c, CancellationToken ct) =>
        !IsLeaver(c) && await InDepartmentScope(c, OffboardingPermissions.InterviewRead, ct);
}

internal static class ExitLog
{
    public static void Add(OnboardingDbContext db, Guid caseId, string kind, Guid? actor, DateTimeOffset now, object? data = null) =>
        db.ExitEvents.Add(new ExitCaseEvent(caseId, kind, actor, now, data));
}

/// <summary>Копіює пункти шаблону звільнення в задачі справи (строки від останнього дня) і додає пункт «передати справи новачків».</summary>
internal sealed class ExitBuilder(OnboardingDbContext db, TimeProvider time)
{
    public const string HandoverTitle = "Передати справи новачків (керівник чи наставник активних справ адаптації)";

    public async Task<List<ExitTask>> AddTasks(ExitCase c, Guid templateId, CancellationToken ct)
    {
        var today = Kyiv.Today(time);
        var items = await db.Items.AsNoTracking().Where(i => i.TemplateId == templateId && i.Process == TemplateProcesses.Offboarding)
            .OrderBy(i => i.SortOrder).ThenBy(i => i.Id).ToListAsync(ct);
        var created = new List<ExitTask>();
        foreach (var item in items)
        {
            var task = ExitTask.Create(c, item.Id, item.Phase, item.Category, item.Title, item.Description, item.AssigneeKind, item.AssigneeRole,
                item.OffsetDays, null, false, item.RequiresApproval, item.SortOrder, item.ProcessStep, today);
            db.ExitTasks.Add(task);
            created.Add(task);
        }
        // Працівник — керівник чи наставник активних справ адаптації: кадровику додається пункт «передати справи» (запит усередині модуля).
        if (c.LeaverUserId is { } leaver && await ActiveOnboardingRoles(leaver).AnyAsync(ct))
        {
            var order = created.Count == 0 ? 1 : created.Max(t => t.SortOrder) + 1;
            var task = ExitTask.Create(c, null, ExitPhases.BeforeLastDay, Categories.Handover, HandoverTitle, null, AssigneeKinds.Role, "hr_admin",
                -2, null, false, false, order, 5, today);
            db.ExitTasks.Add(task);
            created.Add(task);
        }
        return created;
    }

    /// <summary>Активні справи адаптації, де працівник керівник чи наставник: (id справи, роль, посада новачка, підрозділ).</summary>
    public IQueryable<ExitRoleRow> ActiveOnboardingRoles(Guid userId) =>
        db.Cases.AsNoTracking().Where(x => (x.Status == CaseStatuses.Preboarding || x.Status == CaseStatuses.Probation || x.Status == CaseStatuses.Extended)
                && (x.ManagerUserId == userId || x.MentorUserId == userId))
            .Select(x => new ExitRoleRow(x.Id, x.ManagerUserId == userId ? "manager" : "mentor", x.PositionName, x.DepartmentName));
}

internal sealed record ExitRoleRow(Guid CaseId, string Role, string PositionName, string DepartmentName);
