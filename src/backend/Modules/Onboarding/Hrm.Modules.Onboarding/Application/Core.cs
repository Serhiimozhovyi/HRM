using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Onboarding.Domain;
using Hrm.Modules.Onboarding.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Onboarding.Application;

/// <summary>Налаштування Onboarding (Settings, ADR-0006): значення за замовчуванням у коді дублюються міграцією.</summary>
public static class OnboardingSettings
{
    public const string ProbationDays = "onboarding.probation-days";
    public const int DefaultProbationDays = 90;
    public const string ProbationMaxDays = "onboarding.probation-max-days";
    public const int DefaultProbationMaxDays = 180;
    public const string CheckpointDays = "onboarding.checkpoint-days";
    public const string DefaultCheckpointDays = "1,3,7,30,90";
    public const string RemindBeforeDays = "onboarding.remind-before-days";
    public const int DefaultRemindBeforeDays = 2;
    public const string EscalateAfterDays = "onboarding.escalate-after-days";
    public const int DefaultEscalateAfterDays = 3;
    public const string CheckpointGraceDays = "onboarding.checkpoint-grace-days";
    public const int DefaultCheckpointGraceDays = 5;
    public const string DecisionRemindDays = "onboarding.decision-remind-days";
    public const string DefaultDecisionRemindDays = "14,3";
    /// <summary>За скільки днів до виходу нагадати керівнику про робоче місце; 0 — не нагадувати.</summary>
    public const string WorkplaceRemindDays = "onboarding.workplace-remind-days";
    public const int DefaultWorkplaceRemindDays = 3;
    public const string RetentionDays = "onboarding.retention-days";
    public const int DefaultRetentionDays = 180;
    public const string WelcomeTemplate = "onboarding.welcome-template";
    public const string DefaultWelcomeTemplate = OnboardingTemplateCodes.Welcome;
    public const string WelcomeBring = "onboarding.welcome-bring";
    public const string DefaultWelcomeBring =
        "паспорт; РНОКПП; військово-обліковий документ (за наявності); документ про освіту; трудова книжка (за наявності); фото 3×4";

    public static IReadOnlyList<int> ParseDays(string value, string fallback)
    {
        static List<int> Parse(string s) => s.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => int.TryParse(p, out var n) && n is > 0 and <= 3650 ? n : 0).Where(n => n > 0).Distinct().Order().ToList();
        var parsed = Parse(value);
        return parsed.Count > 0 ? parsed : Parse(fallback);
    }
}

public static class OnboardingFileOwner
{
    public const string Module = "Onboarding";
    public const string Task = "onboarding_task";

    /// <summary>Файли пунктів звільнення (заява, наказ, акти): власна політика доступу.</summary>
    public const string ExitTask = "offboarding_task";
}

/// <summary>Календарні дні за Києвом (строки задач і точок).</summary>
internal static class Kyiv
{
    public static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    public static DateOnly Today(TimeProvider time) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), Zone).DateTime);
}

internal static class Concurrency
{
    private const int Attempts = 3;

    /// <summary>Повторює дію, якщо рядок змінили паралельно (xmin): контекст очищається, дані читаються заново.</summary>
    public static async Task<T> Retry<T>(OnboardingDbContext db, Func<Task<T>> action)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await action();
            }
            catch (DbUpdateConcurrencyException)
            {
                db.ChangeTracker.Clear();
                if (attempt >= Attempts)
                    throw new AppException("concurrent_update", "Дані змінено паралельно. Оновіть сторінку й повторіть дію.", 409);
            }
        }
    }
}

/// <summary>
/// Область видимості справ (TDD, «Права й області»): справа видима через підрозділ дозволу або, для області own, якщо я її
/// керівник чи автор; картку (<c>onboarding.case.read</c>) відкривають ще керівник і наставник справи. Чужа справа не
/// відрізняється від неіснуючої: 404. Новачок справи не діє щодо неї як кадровик, керівник чи погоджувач (лише «Мій план»).
/// </summary>
internal sealed class CaseAccess(OnboardingDbContext db, IDataScope scope, ICurrentUser user)
{
    public static NotFoundException NotFound() => new("case_not_found", "Справу новачка не знайдено.");

    public Guid Me => user.UserId ?? throw new ForbiddenException();

    /// <summary>Справа в області дозволу (підрозділ або own: керівник чи автор), без зв'язку «наставник».</summary>
    public async Task<bool> InScope(OnboardingCase c, string permission, CancellationToken ct)
    {
        if (!user.Has(permission)) return false;
        var allowed = await scope.DepartmentIds(permission, ct);
        return allowed.Allows(c.DepartmentId)
            || (allowed.Own && user.UserId is { } me && (c.ManagerUserId == me || c.CreatedBy == me));
    }

    public async Task<bool> CanSee(OnboardingCase c, string permission, CancellationToken ct)
    {
        // Самому новачку справа в кадровому вигляді не віддається (лише «Мій план»: без коментарів виконавців і оцінок),
        // навіть якщо в нього є кадрова роль.
        if (IsNewcomer(c)) return false;
        if (permission == OnboardingPermissions.CaseRead && (IsManager(c) || IsMentor(c))) return true;
        return await InScope(c, permission, ct);
    }

    public async Task<OnboardingCase> Load(Guid id, string permission, CancellationToken ct)
    {
        var c = await db.Cases.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null || !await CanSee(c, permission, ct)) throw NotFound();
        return c;
    }

    public async Task<IQueryable<OnboardingCase>> Visible(string permission, CancellationToken ct)
    {
        var allowed = await scope.DepartmentIds(permission, ct);
        IQueryable<OnboardingCase> query = db.Cases;
        if (allowed.Unrestricted) return query;
        var ids = allowed.DepartmentIds.ToList();
        var me = allowed.Own ? user.UserId : null;
        return query.Where(c => ids.Contains(c.DepartmentId) || (me != null && (c.ManagerUserId == me || c.CreatedBy == me)));
    }

    /// <summary>
    /// Кадровик справи: дозвіл <c>onboarding.case.manage</c> і його область на підрозділ справи (дозвіл і область — того самого
    /// коду). Новачок справи кадровиком своєї справи не буває.
    /// </summary>
    public async Task<bool> CanManage(OnboardingCase c, CancellationToken ct) =>
        !IsNewcomer(c) && user.Has(OnboardingPermissions.CaseManage)
        && (await scope.DepartmentIds(OnboardingPermissions.CaseManage, ct)).Allows(c.DepartmentId);

    /// <summary>Справа для кадрової дії; без права — 404.</summary>
    public async Task<OnboardingCase> LoadForManage(Guid id, CancellationToken ct)
    {
        var c = await db.Cases.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null || !await CanManage(c, ct)) throw NotFound();
        return c;
    }

    /// <summary>Лише керівник справи (не кадровик): рішення по ВТ.</summary>
    public async Task<OnboardingCase> LoadAsManager(Guid id, CancellationToken ct)
    {
        var c = await db.Cases.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null || !IsManager(c) || IsNewcomer(c)) throw NotFound();
        return c;
    }

    /// <summary>Редагування плану: керівник своєї справи або кадровик (<c>onboarding.case.manage</c>) у своїй області.</summary>
    public async Task<OnboardingCase> LoadForPlanEdit(Guid id, CancellationToken ct)
    {
        var c = await db.Cases.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null || !await CanEditPlan(c, ct)) throw NotFound();
        return c;
    }

    public async Task<bool> CanEditPlan(OnboardingCase c, CancellationToken ct) =>
        !IsNewcomer(c) && (IsManager(c) || await CanManage(c, ct));

    /// <summary>Погодження пункту: керівник справи; без керівника — кадровик справи.</summary>
    public async Task<bool> CanApprove(OnboardingCase c, CancellationToken ct) =>
        !IsNewcomer(c) && (IsManager(c) || (c.ManagerUserId is null && await CanManage(c, ct)));

    public bool IsManager(OnboardingCase c) => user.UserId is { } me && c.ManagerUserId == me;
    public bool IsMentor(OnboardingCase c) => user.UserId is { } me && c.MentorUserId == me;
    public bool IsNewcomer(OnboardingCase c) => user.UserId is { } me && c.NewcomerUserId == me;

    public async Task<bool> CanSeeFeedback(OnboardingCase c, CancellationToken ct) =>
        !IsNewcomer(c) && (IsManager(c)
            || (user.Has(OnboardingPermissions.FeedbackRead) && (await scope.DepartmentIds(OnboardingPermissions.FeedbackRead, ct)).Allows(c.DepartmentId)));
}

internal static class CaseLog
{
    /// <summary>Подія в історії справи свого процесу: <c>case_event</c> для прийому, <c>exit_case_event</c> для звільнення.</summary>
    public static void AddFor(OnboardingDbContext db, ITaskCase c, string kind, Guid? actor, DateTimeOffset now, object? data = null)
    {
        if (c is ExitCase) db.ExitEvents.Add(new ExitCaseEvent(c.Id, kind, actor, now, data));
        else db.Events.Add(new CaseEvent(c.Id, kind, actor, now, data));
    }

    public static void Add(OnboardingDbContext db, Guid caseId, string kind, Guid? actor, DateTimeOffset now, object? data = null) =>
        db.Events.Add(new CaseEvent(caseId, kind, actor, now, data));
}

/// <summary>Копіює пункти шаблону в задачі справи й планує контрольні точки.</summary>
internal sealed class CaseBuilder(OnboardingDbContext db, IOrgDirectory org, ISettings settings, TimeProvider time)
{
    /// <summary>Найточніший активний шаблон справи; без жодного — null (міграція гарантує шаблон за замовчуванням).</summary>
    public async Task<Guid?> SelectTemplate(Guid? positionId, Guid departmentId, CancellationToken ct, string process = TemplateProcesses.Onboarding)
    {
        var chain = await org.GetAncestors(departmentId, ct);
        var keys = await db.Templates.AsNoTracking().Where(t => t.Active && t.Process == process)
            .Select(t => new TemplateKey(t.Id, t.PositionId, t.DepartmentId, t.IsDefault, t.Process)).ToListAsync(ct);
        return TemplateSelector.Select(keys, positionId, chain, process);
    }

    /// <summary>Додає задачі з пунктів шаблону; пункти, що збігаються з уже наявними задачами справи (назва й категорія), пропускаються.</summary>
    public async Task<List<CaseTask>> AddTasks(OnboardingCase c, Guid templateId, IReadOnlyCollection<CaseTask> existing, CancellationToken ct)
    {
        var today = Kyiv.Today(time);
        var items = await db.Items.AsNoTracking().Where(i => i.TemplateId == templateId && i.Process == TemplateProcesses.Onboarding).OrderBy(i => i.SortOrder).ThenBy(i => i.Id).ToListAsync(ct);
        var created = new List<CaseTask>();
        foreach (var item in items)
        {
            if (existing.Any(t => t.Title == item.Title && t.Category == item.Category)) continue;
            var task = CaseTask.Create(c, item.Id, item.Phase, item.Category, item.Title, item.Description, item.AssigneeKind,
                item.AssigneeRole, item.OffsetDays, null, false, item.RequiresApproval, item.SortOrder, item.ProcessStep, today, item.DocumentRequired);
            db.Tasks.Add(task);
            created.Add(task);
        }
        return created;
    }

    /// <summary>
    /// Створює відсутні контрольні точки й переносить ті, що не закриті, коли змінилася дата виходу. Точка, строк якої разом із
    /// grace минув ще до планування (дата виходу в минулому), позначається пропущеною без повідомлення HRBP; кадровикам іде
    /// одне зведення <see cref="OnboardingCheckpointsBackfilled"/>.
    /// </summary>
    public async Task PlanCheckpoints(OnboardingCase c, CancellationToken ct)
    {
        if (c.StartDate is not { } start) return;
        var days = OnboardingSettings.ParseDays(
            await settings.Get(OnboardingSettings.CheckpointDays, OnboardingSettings.DefaultCheckpointDays, ct), OnboardingSettings.DefaultCheckpointDays);
        var grace = await settings.Get(OnboardingSettings.CheckpointGraceDays, OnboardingSettings.DefaultCheckpointGraceDays, ct);
        var today = Kyiv.Today(time);
        var now = time.GetUtcNow();
        var backfilled = new List<int>();
        var definitions = await db.CheckpointDefinitions.AsNoTracking().Where(d => d.Active && days.Contains(d.Day)).OrderBy(d => d.Day).ToListAsync(ct);
        var existing = await db.Checkpoints.Where(x => x.CaseId == c.Id).ToListAsync(ct);
        foreach (var definition in definitions)
        {
            var due = Deadlines.CheckpointDue(start, definition.Day);
            var status = CheckpointRules.StatusFor(CheckpointStatuses.Scheduled, due, today, grace);
            var found = existing.FirstOrDefault(x => x.DefinitionId == definition.Id && x.Status != CheckpointStatuses.Done && x.Day == definition.Day)
                ?? existing.FirstOrDefault(x => x.DefinitionId == definition.Id && x.Status != CheckpointStatuses.Done);
            Checkpoint? planned = null;
            if (found is not null)
            {
                if (found.DueDate != due || found.Status != status)
                {
                    found.Reschedule(due, definition.Day, status);
                    planned = found;
                }
            }
            else if (!existing.Any(x => x.DefinitionId == definition.Id))
                db.Checkpoints.Add(planned = new Checkpoint(c.Id, definition, definition.Day, due, status));
            if (planned is { Status: CheckpointStatuses.Missed })
            {
                planned.MarkMissedSilently(now);
                backfilled.Add(definition.Day);
            }
        }
        if (backfilled.Count > 0)
        {
            c.RaiseCheckpointsBackfilled(backfilled);
            CaseLog.Add(db, c.Id, "checkpoints_backfilled", null, now, new { days = backfilled });
        }
    }
}

/// <summary>Імена користувачів справи (керівник, наставник, кадровик) для карток.</summary>
internal static class UserNames
{
    public static async Task<Dictionary<Guid, UserRef>> Load(IAccessDirectory access, IEnumerable<Guid?> ids, CancellationToken ct)
    {
        var distinct = ids.Where(i => i is not null).Select(i => i!.Value).Distinct().ToList();
        return (await access.GetUsers(distinct, ct)).ToDictionary(u => u.UserId);
    }
}
