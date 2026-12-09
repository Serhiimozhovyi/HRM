using FluentValidation;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Files.Contracts;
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

public static class ExecutorRoles
{
    /// <summary>Ролі, яким можна призначати задачі «за роллю» (Access seed + нова роль АГВ).</summary>
    public static readonly IReadOnlyList<string> All = ["hr_admin", "it_admin", OnboardingRoles.Facilities];
}

/// <summary>
/// Виконавець за роллю: роль з дозволом <c>onboarding.task.execute</c> і її <b>власна</b> область (кожне призначення ролі
/// має свій підрозділ-корінь). Задача видима, якщо підрозділ справи в області призначення саме цієї ролі.
/// </summary>
internal sealed class ExecutorScopes(ICurrentUser user, IOrgDirectory org)
{
    private List<(string Role, DepartmentScope Scope)>? _scopes;

    public async Task<IReadOnlyList<(string Role, DepartmentScope Scope)>> Load(CancellationToken ct)
    {
        if (_scopes is not null) return _scopes;
        var list = new List<(string, DepartmentScope)>();
        foreach (var grant in user.Grants.Where(g => g.Permissions.Contains(OnboardingPermissions.TaskExecute)))
        {
            var scope = await ScopeResolver.Resolve([grant], OnboardingPermissions.TaskExecute,
                (id, c) => org.GetSubtree(id, c), (id, c) => org.GetEnterpriseDepartments(id, c), ct);
            list.Add((grant.RoleCode, scope));
        }
        return _scopes = list;
    }

    public async Task<bool> Allows(string? role, Guid departmentId, CancellationToken ct) =>
        role is not null && (await Load(ct)).Any(s => s.Role == role && s.Scope.Allows(departmentId));
}

/// <summary>Хто бачить і виконує задачу: призначений користувач або виконавець ролі в області; керівник/кадровик — як справу.</summary>
internal sealed class TaskAccess(OnboardingDbContext db, ICurrentUser user, ExecutorScopes executors, CaseAccess caseAccess)
{
    public static NotFoundException NotFound() => new("task_not_found", "Задачу не знайдено.");

    public bool IsAssignee(CaseTask task) => user.UserId is { } me && task.AssigneeUserId == me;

    /// <summary>Виконавець: призначений користувач або роль в області; новачок не виконує задач ролей у власній справі.</summary>
    public async Task<bool> CanPerform(CaseTask task, OnboardingCase c, CancellationToken ct) =>
        IsAssignee(task)
        || (task.AssigneeKind == AssigneeKinds.Role && !caseAccess.IsNewcomer(c) && await executors.Allows(task.AssigneeRole, c.DepartmentId, ct));

    public async Task<bool> CanSee(CaseTask task, OnboardingCase c, CancellationToken ct) =>
        await CanPerform(task, c, ct) || (user.Has(OnboardingPermissions.CaseRead) && await caseAccess.CanSee(c, OnboardingPermissions.CaseRead, ct));

    /// <summary>Задача для виконання: чужа — 404.</summary>
    public async Task<(CaseTask Task, OnboardingCase Case)> LoadForPerform(Guid taskId, CancellationToken ct)
    {
        var task = await db.Tasks.FirstOrDefaultAsync(t => t.Id == taskId, ct);
        var c = task is null ? null : await db.Cases.FirstOrDefaultAsync(x => x.Id == task.CaseId, ct);
        if (task is null || c is null || !await CanPerform(task, c, ct)) throw NotFound();
        return (task, c);
    }

    public async Task<(CaseTask Task, OnboardingCase Case)> LoadForPlanEdit(Guid taskId, CancellationToken ct)
    {
        var task = await db.Tasks.FirstOrDefaultAsync(t => t.Id == taskId, ct);
        var c = task is null ? null : await db.Cases.FirstOrDefaultAsync(x => x.Id == task.CaseId, ct);
        if (task is null || c is null || !await caseAccess.CanEditPlan(c, ct)) throw NotFound();
        return (task, c);
    }

    public async Task<(CaseTask Task, OnboardingCase Case)> LoadForApprove(Guid taskId, CancellationToken ct)
    {
        var task = await db.Tasks.FirstOrDefaultAsync(t => t.Id == taskId, ct);
        var c = task is null ? null : await db.Cases.FirstOrDefaultAsync(x => x.Id == task.CaseId, ct);
        if (task is null || c is null || !await caseAccess.CanApprove(c, ct)) throw NotFound();
        return (task, c);
    }
}

/// <summary>
/// Файл задачі бачить її виконавець і ті, хто бачить справу. Кадрові документи (<c>hr_document</c>, зокрема наказ за рішенням по ВТ)
/// і файли з задач новачка — лише виконавцю задачі й тим, хто бачить відгуки (керівник справи, HRBP, кадровик): у них можуть
/// бути ПД і оцінка працівника.
/// </summary>
internal sealed class TaskFileAccessPolicy(OnboardingDbContext db, TaskAccess access, CaseAccess caseAccess, IFeatureToggles toggles) : IFileAccessPolicy
{
    public string OwnerModule => OnboardingFileOwner.Module;
    public string OwnerType => OnboardingFileOwner.Task;

    public async Task<bool> CanRead(Guid ownerId, Guid fileId, CancellationToken ct = default)
    {
        if (!await toggles.IsEnabled(OnboardingModule.ModuleFeature.Key, ct)) return false;
        var task = await db.Tasks.AsNoTracking().FirstOrDefaultAsync(t => t.Id == ownerId, ct);
        if (task is null || task.FileId != fileId) return false;
        var c = await db.Cases.AsNoTracking().FirstOrDefaultAsync(x => x.Id == task.CaseId, ct);
        if (c is null) return false;
        if (await access.CanPerform(task, c, ct)) return true;
        var restricted = task.Category == Categories.HrDocument || task.AssigneeKind == AssigneeKinds.Newcomer;
        return restricted ? await caseAccess.CanSeeFeedback(c, ct) : await access.CanSee(task, c, ct);
    }
}

// ---- Редагування плану ----

public sealed record AddTaskCommand(
    Guid CaseId, string Phase, string Category, string Title, string? Description, string AssigneeKind, string? AssigneeRole,
    int? OffsetDays, DateOnly? DueDate, bool RequiresApproval) : ICommand<TaskDto>;

internal static class TaskRules
{
    public static void Common<T>(AbstractValidator<T> v, Func<T, string> title, Func<T, string?> description, Func<T, string> kind, Func<T, string?> role)
    {
        v.RuleFor(x => title(x)).NotEmpty().MaximumLength(300).WithMessage("Вкажіть назву пункту (до 300 символів).");
        v.RuleFor(x => description(x)).MaximumLength(2000).WithMessage("Опис не може бути довшим за 2000 символів.");
        v.RuleFor(x => kind(x)).Must(AssigneeKinds.All.Contains).WithMessage("Невідомий тип виконавця.");
        v.RuleFor(x => role(x)).Must((x, r) => kind(x) != AssigneeKinds.Role ? r is null : r is not null && ExecutorRoles.All.Contains(r))
            .WithMessage("Для виконавця-ролі вкажіть роль: hr_admin, it_admin або facilities; для інших типів роль не вказується.");
    }
}

internal sealed class AddTaskValidator : AbstractValidator<AddTaskCommand>
{
    public AddTaskValidator()
    {
        TaskRules.Common(this, x => x.Title, x => x.Description, x => x.AssigneeKind, x => x.AssigneeRole);
        RuleFor(x => x.Phase).Must(Phases.All.Contains).WithMessage("Невідома фаза.");
        RuleFor(x => x.Category).Must(Categories.All.Contains).WithMessage("Невідома категорія.");
        RuleFor(x => x.OffsetDays).InclusiveBetween(-60, 365).When(x => x.OffsetDays is not null).WithMessage("Строк від дати виходу — від −60 до 365 днів.");
    }
}

/// <summary>DTO однієї задачі з іменами виконавця й того, хто закрив.</summary>
internal sealed class TaskMapper(IAccessDirectory directory, TimeProvider time)
{
    public async Task<TaskDto> One(CaseTask task, CancellationToken ct) =>
        CaseViews.ToDto(task, Kyiv.Today(time), await UserNames.Load(directory, [task.AssigneeUserId, task.DoneBy], ct));
}

internal sealed class AddTaskHandler(OnboardingDbContext db, CaseAccess caseAccess, TaskMapper mapper, ICurrentUser user, TimeProvider time)
    : ICommandHandler<AddTaskCommand, TaskDto>
{
    public Task<TaskDto> Handle(AddTaskCommand command, CancellationToken ct) =>
        Concurrency.Retry(db, async () =>
        {
            var c = await caseAccess.LoadForPlanEdit(command.CaseId, ct);
            c.EnsureActive();
            var today = Kyiv.Today(time);
            if (command.DueDate is { } due && (due < today.AddDays(-30) || due > today.AddDays(730)))
                throw new AppException("due_out_of_range", "Строк має бути в межах від 30 днів тому до 2 років уперед.");
            var order = (await db.Tasks.Where(t => t.CaseId == c.Id).Select(t => (int?)t.SortOrder).MaxAsync(ct) ?? 0) + 1;
            // Строк: явна дата — вручну; зсув від дати виходу — перераховується; нічого — «одразу».
            var task = CaseTask.Create(c, null, command.Phase, command.Category, command.Title, command.Description, command.AssigneeKind,
                command.AssigneeRole, command.DueDate is null ? command.OffsetDays : null, command.DueDate, command.DueDate is not null,
                command.RequiresApproval, order, null, today);
            db.Tasks.Add(task);
            CaseLog.Add(db, c.Id, "task_added", user.UserId, time.GetUtcNow(), new { taskId = task.Id, category = task.Category });
            await db.SaveChangesAsync(ct);
            return await mapper.One(task, ct);
        });
}

public sealed record EditTaskCommand(
    Guid TaskId, string Title, string? Description, string AssigneeKind, string? AssigneeRole, DateOnly? DueDate) : ICommand<TaskDto>;

internal sealed class EditTaskValidator : AbstractValidator<EditTaskCommand>
{
    public EditTaskValidator() => TaskRules.Common(this, x => x.Title, x => x.Description, x => x.AssigneeKind, x => x.AssigneeRole);
}

internal sealed class EditTaskHandler(OnboardingDbContext db, TaskAccess access, TaskMapper mapper, ICurrentUser user, TimeProvider time)
    : ICommandHandler<EditTaskCommand, TaskDto>
{
    public Task<TaskDto> Handle(EditTaskCommand command, CancellationToken ct) =>
        Concurrency.Retry(db, async () =>
        {
            var (task, c) = await access.LoadForPlanEdit(command.TaskId, ct);
            c.EnsureActive();
            var today = Kyiv.Today(time);
            if (command.DueDate is { } due && (due < today.AddDays(-30) || due > today.AddDays(730)))
                throw new AppException("due_out_of_range", "Строк має бути в межах від 30 днів тому до 2 років уперед.");
            task.Edit(command.Title, command.Description, command.AssigneeKind, command.AssigneeRole, command.DueDate, command.DueDate is not null, c);
            CaseLog.Add(db, c.Id, "task_edited", user.UserId, time.GetUtcNow(), new { taskId = task.Id });
            await db.SaveChangesAsync(ct);
            return await mapper.One(task, ct);
        });
}

public sealed record SkipTaskCommand(Guid TaskId) : ICommand<TaskDto>;

internal sealed class SkipTaskHandler(OnboardingDbContext db, TaskAccess access, TaskMapper mapper, ICurrentUser user, TimeProvider time)
    : ICommandHandler<SkipTaskCommand, TaskDto>
{
    public Task<TaskDto> Handle(SkipTaskCommand command, CancellationToken ct) =>
        Concurrency.Retry(db, async () =>
        {
            var (task, c) = await access.LoadForPlanEdit(command.TaskId, ct);
            c.EnsureActive();
            var now = time.GetUtcNow();
            task.Skip(user.UserId ?? throw new ForbiddenException(), now);
            CaseLog.Add(db, c.Id, "task_skipped", user.UserId, now, new { taskId = task.Id });
            await db.SaveChangesAsync(ct);
            return await mapper.One(task, ct);
        });
}

// ---- Одноступеневе погодження (ADR-0011) ----

public sealed record ApproveTaskCommand(Guid TaskId) : ICommand<TaskDto>;
public sealed record RejectTaskCommand(Guid TaskId, string Comment) : ICommand<TaskDto>;

internal sealed class RejectTaskValidator : AbstractValidator<RejectTaskCommand>
{
    public RejectTaskValidator() =>
        RuleFor(x => x.Comment).NotEmpty().MaximumLength(2000).WithMessage("Вкажіть причину відхилення (до 2000 символів).");
}

internal sealed class ApproveTaskHandler(OnboardingDbContext db, TaskAccess access, TaskMapper mapper, ICurrentUser user, TimeProvider time)
    : ICommandHandler<ApproveTaskCommand, TaskDto>
{
    public Task<TaskDto> Handle(ApproveTaskCommand command, CancellationToken ct) =>
        Concurrency.Retry(db, async () =>
        {
            var (task, c) = await access.LoadForApprove(command.TaskId, ct);
            c.EnsureActive();
            var now = time.GetUtcNow();
            task.Approve(user.UserId!.Value, now, c);
            CaseLog.Add(db, c.Id, "task_approved", user.UserId, now, new { taskId = task.Id });
            await db.SaveChangesAsync(ct);
            return await mapper.One(task, ct);
        });
}

internal sealed class RejectTaskHandler(OnboardingDbContext db, TaskAccess access, TaskMapper mapper, ICurrentUser user, TimeProvider time)
    : ICommandHandler<RejectTaskCommand, TaskDto>
{
    public Task<TaskDto> Handle(RejectTaskCommand command, CancellationToken ct) =>
        Concurrency.Retry(db, async () =>
        {
            var (task, c) = await access.LoadForApprove(command.TaskId, ct);
            c.EnsureActive();
            var now = time.GetUtcNow();
            task.Reject(user.UserId!.Value, now, command.Comment);
            CaseLog.Add(db, c.Id, "task_rejected", user.UserId, now, new { taskId = task.Id });
            await db.SaveChangesAsync(ct);
            return await mapper.One(task, ct);
        });
}

// ---- Виконання ----

public sealed record CompleteTaskCommand(Guid TaskId, string? Comment, Guid? FileId, string? WorkEmail) : ICommand<TaskDto>;

internal sealed class CompleteTaskValidator : AbstractValidator<CompleteTaskCommand>
{
    public CompleteTaskValidator()
    {
        RuleFor(x => x.Comment).MaximumLength(2000).WithMessage("Коментар не може бути довшим за 2000 символів.");
        RuleFor(x => x.WorkEmail).Must(e => e is null || InputRules.IsEmail(e)).WithMessage("Вкажіть коректний робочий email.");
    }
}

internal sealed class CompleteTaskHandler(OnboardingDbContext db, TaskAccess access, TaskMapper mapper, ICurrentUser user, TimeProvider time)
    : ICommandHandler<CompleteTaskCommand, TaskDto>
{
    public Task<TaskDto> Handle(CompleteTaskCommand command, CancellationToken ct) =>
        Concurrency.Retry(db, async () =>
        {
            var (task, c) = await access.LoadForPerform(command.TaskId, ct);
            if (command.FileId is { } fileId && task.FileId != fileId)
                throw new AppException("file_not_attached", "Файл не завантажено до цієї задачі.");
            // Обліковий запис: без робочого email задачу не закрити, email стає робочою адресою справи (прив'язка новачка).
            // Адреса, що вже стоїть в іншій активній справі, — помилка (інакше автоприв'язка не спрацює або прив'яже не того).
            if (task.Category == Categories.Account)
            {
                if (string.IsNullOrWhiteSpace(command.WorkEmail))
                    throw new AppException("work_email_required", "Для задачі «обліковий запис» вкажіть робочий email новачка.");
                var norm = OnboardingCase.NormalizeEmail(command.WorkEmail);
                if (await db.Cases.AnyAsync(x => x.Id != c.Id && x.WorkEmailNorm == norm
                        && (x.Status == CaseStatuses.Preboarding || x.Status == CaseStatuses.Probation || x.Status == CaseStatuses.Extended), ct))
                    throw new AppException("work_email_in_use", "Цей робочий email уже вказано в іншій активній справі новачка.", 409);
            }
            else if (!string.IsNullOrWhiteSpace(command.WorkEmail))
                throw new AppException("work_email_not_applicable", "Робочий email вказується лише в задачі «обліковий запис».");

            var now = time.GetUtcNow();
            task.Complete(user.UserId!.Value, now, command.Comment);
            if (task.Category == Categories.Account)
            {
                c.SetWorkEmail(command.WorkEmail!);
                db.Touch(c);
            }
            CaseLog.Add(db, c.Id, "task_done", user.UserId, now, new { taskId = task.Id, category = task.Category });
            await db.SaveChangesAsync(ct);
            return await mapper.One(task, ct);
        });
}

public sealed record UploadTaskFileCommand(Guid TaskId, Stream Content, string Name, string ContentType) : ICommand<TaskDto>;

internal sealed class UploadTaskFileHandler(OnboardingDbContext db, TaskAccess access, TaskMapper mapper, IFileStore files)
    : ICommandHandler<UploadTaskFileCommand, TaskDto>
{
    public async Task<TaskDto> Handle(UploadTaskFileCommand command, CancellationToken ct)
    {
        var (task, c) = await access.LoadForPerform(command.TaskId, ct);
        if (!task.IsUnfinished || !c.IsActive) throw new AppException("task_closed", "До закритої задачі файл не додається.", 409);
        var stored = await files.Save(new FileOwner(OnboardingFileOwner.Module, OnboardingFileOwner.Task, task.Id),
            command.Content, command.Name, command.ContentType, ct);
        var previous = task.FileId;
        task.AttachFile(stored.Id);
        db.Touch(task);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            // Задачу не оновлено (паралельна зміна, збій БД): збережений файл ні до чого не прив'язаний — видаляємо його.
            await files.Delete(stored.Id, CancellationToken.None);
            throw;
        }
        if (previous is { } old) await files.Delete(old, ct);
        return await mapper.One(task, ct);
    }
}

// ---- Черга «Мої задачі» ----

public sealed record ListMyTasksQuery(string? Status, bool? Overdue, string? Cursor, int Limit) : IQuery<Page<QueueTaskDto>>;

internal sealed class ListMyTasksHandler(OnboardingDbContext db, ExecutorScopes executors, ICurrentUser user, TimeProvider time)
    : IQueryHandler<ListMyTasksQuery, Page<QueueTaskDto>>
{
    public async Task<Page<QueueTaskDto>> Handle(ListMyTasksQuery query, CancellationToken ct)
    {
        var limit = Math.Clamp(query.Limit, 1, 100);
        var today = Kyiv.Today(time);
        var me = user.UserId;
        var scopes = await executors.Load(ct);
        var roles = scopes.Select(s => s.Role).Distinct().ToList();
        var unrestricted = scopes.Any(s => s.Scope.Unrestricted);
        var departments = scopes.SelectMany(s => s.Scope.DepartmentIds).Distinct().ToList();

        var status = query.Status switch
        {
            "done" => TaskStatuses.Done,
            "open" or null or "" => TaskStatuses.Open,
            _ => throw new AppException("invalid_status", "Статус має бути open або done.", 400)
        };
        // Попередній відбір у SQL: ролі й підрозділи; точна пара «роль × область» перевіряється нижче.
        var q = from t in db.Tasks.AsNoTracking()
                join c in db.Cases.AsNoTracking() on t.CaseId equals c.Id
                where t.Status == status && c.Status != CaseStatuses.Cancelled
                      && ((t.AssigneeKind == AssigneeKinds.Role && t.AssigneeRole != null && roles.Contains(t.AssigneeRole)
                           && (unrestricted || departments.Contains(c.DepartmentId)))
                          || (me != null && t.AssigneeUserId == me))
                select new { Task = t, Case = c };
        if (query.Overdue == true) q = q.Where(x => x.Task.DueDate < today);
        if (query.Cursor is not null && Guid.TryParse(query.Cursor, out var after)) q = q.Where(x => x.Task.Id.CompareTo(after) < 0);

        var result = new List<QueueTaskDto>();
        Guid? last = null;
        var more = false;
        var skip = 0;
        while (result.Count < limit && !more)
        {
            var batch = await q.OrderByDescending(x => x.Task.Id).Skip(skip).Take(limit * 2).ToListAsync(ct);
            if (batch.Count == 0) break;
            skip += batch.Count;
            foreach (var x in batch)
            {
                var mine = me is not null && x.Task.AssigneeUserId == me;
                var byRole = x.Task.AssigneeKind == AssigneeKinds.Role && scopes.Any(s => s.Role == x.Task.AssigneeRole && s.Scope.Allows(x.Case.DepartmentId));
                if (!mine && !byRole) continue;
                if (result.Count == limit) { more = true; break; }
                result.Add(Map(x.Task, x.Case, today));
                last = x.Task.Id;
            }
            if (batch.Count < limit * 2) break;
        }
        return new Page<QueueTaskDto>(result, more && last is { } id ? id.ToString() : null);
    }

    public static QueueTaskDto Map(CaseTask t, OnboardingCase c, DateOnly today) => new(
        t.Id, c.Id, t.Title, t.Description, t.Category, t.Phase, t.DueDate, CaseViews.IsOverdue(t, today), t.Status, c.NewcomerName,
        c.PositionName, c.DepartmentName, c.StartDate, c.WorkEmail, t.AssigneeRole, t.RequiresApproval, t.FileId, t.Comment);
}
