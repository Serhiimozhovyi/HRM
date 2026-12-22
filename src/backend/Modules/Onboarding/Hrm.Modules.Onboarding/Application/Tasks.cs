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
    /// <summary>Ролі, яким можна призначати задачі «за роллю» (Access seed + нова роль АГВ; HRBP — exit interview).</summary>
    public static readonly IReadOnlyList<string> All = ["hr_admin", "it_admin", OnboardingRoles.Facilities, "hrbp"];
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

/// <summary>
/// Хто бачить і виконує задачу: призначений користувач або виконавець ролі в області; керівник/кадровик — як справу. Задача може бути
/// з будь-якої таблиці: спершу шукаємо в <c>case_task</c> (прийом), потім в <c>exit_task</c> (звільнення, лише за тоглом <c>offboarding</c>).
/// Суб'єкт справи (новачок, звільнений) не діє як виконавець за роллю, керівник, кадровик чи погоджувач у власній справі.
/// </summary>
internal sealed class TaskAccess(
    OnboardingDbContext db, ICurrentUser user, ExecutorScopes executors, CaseAccess caseAccess, ExitAccess exitAccess, IFeatureToggles toggles)
{
    public static NotFoundException NotFound() => new("task_not_found", "Задачу не знайдено.");

    public bool IsAssignee(ChecklistTask task) => user.UserId is { } me && task.AssigneeUserId == me;

    public bool IsSubject(ITaskCase c) => c switch
    {
        OnboardingCase onboarding => caseAccess.IsNewcomer(onboarding),
        ExitCase exit => exitAccess.IsLeaver(exit),
        _ => false
    };

    /// <summary>Виконавець: призначений користувач або роль в області; суб'єкт справи не виконує задач ролей у власній справі.</summary>
    public async Task<bool> CanPerform(ChecklistTask task, ITaskCase c, CancellationToken ct) =>
        IsAssignee(task)
        || (task.AssigneeKind == AssigneeKinds.Role && !IsSubject(c) && await executors.Allows(task.AssigneeRole, c.DepartmentId, ct));

    public async Task<bool> CanSee(ChecklistTask task, ITaskCase c, CancellationToken ct) =>
        await CanPerform(task, c, ct) || c switch
        {
            OnboardingCase onboarding => user.Has(OnboardingPermissions.CaseRead) && await caseAccess.CanSee(onboarding, OnboardingPermissions.CaseRead, ct),
            ExitCase exit => user.Has(OffboardingPermissions.CaseRead) && await exitAccess.CanSee(exit, ct),
            _ => false
        };

    public async Task<bool> CanEditPlan(ITaskCase c, CancellationToken ct) => c switch
    {
        OnboardingCase onboarding => await caseAccess.CanEditPlan(onboarding, ct),
        ExitCase exit => await exitAccess.CanEditPlan(exit, ct),
        _ => false
    };

    public async Task<bool> CanApprove(ITaskCase c, CancellationToken ct) => c switch
    {
        OnboardingCase onboarding => await caseAccess.CanApprove(onboarding, ct),
        ExitCase exit => await exitAccess.CanApprove(exit, ct),
        _ => false
    };

    /// <summary>Задача зі справою; для звільнення при вимкненому тоглі — null (404).</summary>
    public async Task<(ChecklistTask Task, ITaskCase Case)?> Find(Guid taskId, CancellationToken ct)
    {
        var task = await db.Tasks.FirstOrDefaultAsync(t => t.Id == taskId, ct);
        if (task is not null)
        {
            var c = await db.Cases.FirstOrDefaultAsync(x => x.Id == task.CaseId, ct);
            return c is null ? null : (task, c);
        }
        if (!await toggles.IsEnabled(OnboardingFeatureKeys.Offboarding, ct)) return null;
        var exitTask = await db.ExitTasks.FirstOrDefaultAsync(t => t.Id == taskId, ct);
        var exit = exitTask is null ? null : await db.ExitCases.FirstOrDefaultAsync(x => x.Id == exitTask.CaseId, ct);
        return exit is null ? null : (exitTask!, exit);
    }

    /// <summary>Задача для виконання: чужа — 404.</summary>
    public async Task<(ChecklistTask Task, ITaskCase Case)> LoadForPerform(Guid taskId, CancellationToken ct)
    {
        if (await Find(taskId, ct) is not { } found || !await CanPerform(found.Task, found.Case, ct)) throw NotFound();
        return found;
    }

    /// <summary>
    /// Документ пункту (файл чи паперовий оригінал): виконавець або кадровик справи. Кадровик додає документ і до чужого виконаного пункту, бо саме він
    /// збирає особову справу. Для паперового оригіналу стан пункту перевіряє обробник (409), тож кадровик проходить завжди.
    /// </summary>
    public async Task<(ChecklistTask Task, ITaskCase Case)> LoadForDocument(Guid taskId, bool paper, CancellationToken ct)
    {
        if (await Find(taskId, ct) is not { } found) throw NotFound();
        var allowed = await CanPerform(found.Task, found.Case, ct) || ((paper || found.Task.DocumentMissing) && await CanManage(found.Case, ct));
        return allowed ? found : throw NotFound();
    }

    public async Task<bool> CanManage(ITaskCase c, CancellationToken ct) => c switch
    {
        OnboardingCase onboarding => await caseAccess.CanManage(onboarding, ct),
        ExitCase exit => await exitAccess.CanManage(exit, ct),
        _ => false
    };

    public async Task<(ChecklistTask Task, ITaskCase Case)> LoadForPlanEdit(Guid taskId, CancellationToken ct)
    {
        if (await Find(taskId, ct) is not { } found || !await CanEditPlan(found.Case, ct)) throw NotFound();
        return found;
    }

    public async Task<(ChecklistTask Task, ITaskCase Case)> LoadForApprove(Guid taskId, CancellationToken ct)
    {
        if (await Find(taskId, ct) is not { } found || !await CanApprove(found.Case, ct)) throw NotFound();
        return found;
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

/// <summary>
/// Файл пункту звільнення (<c>owner_type = offboarding_task</c>): виконавець бачить свій файл; кадрові документи (заява, наказ,
/// розрахунок) — лише виконавець і ті, хто читає причину звільнення (кадровик, HRBP підрозділу); решту — хто бачить справу.
/// </summary>
internal sealed class ExitTaskFileAccessPolicy(OnboardingDbContext db, TaskAccess access, ExitAccess exitAccess, IFeatureToggles toggles) : IFileAccessPolicy
{
    public string OwnerModule => OnboardingFileOwner.Module;
    public string OwnerType => OnboardingFileOwner.ExitTask;

    public async Task<bool> CanRead(Guid ownerId, Guid fileId, CancellationToken ct = default)
    {
        if (!await toggles.IsEnabled(OnboardingModule.ModuleFeature.Key, ct) || !await toggles.IsEnabled(OnboardingFeatureKeys.Offboarding, ct)) return false;
        var task = await db.ExitTasks.AsNoTracking().FirstOrDefaultAsync(t => t.Id == ownerId, ct);
        if (task is null || task.FileId != fileId) return false;
        var c = await db.ExitCases.AsNoTracking().FirstOrDefaultAsync(x => x.Id == task.CaseId, ct);
        if (c is null) return false;
        if (await access.CanPerform(task, c, ct)) return true;
        var restricted = task.Category is Categories.HrDocument or Categories.Settlement || task.AssigneeKind == AssigneeKinds.Leaver;
        return restricted ? await exitAccess.CanReadReason(c, ct) : await access.CanSee(task, c, ct);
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
        v.RuleFor(x => kind(x)).Must(k => AssigneeKinds.All.Contains(k) || AssigneeKinds.Exit.Contains(k)).WithMessage("Невідомий тип виконавця.");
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
    public async Task<TaskDto> One(ChecklistTask task, CancellationToken ct) =>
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
            if (c is ExitCase ? !AssigneeKinds.Exit.Contains(command.AssigneeKind) : command.AssigneeKind == AssigneeKinds.Leaver)
                throw new AppException("validation", "Цей тип виконавця не підходить для цього процесу.");
            task.Edit(command.Title, command.Description, command.AssigneeKind, command.AssigneeRole, command.DueDate, command.DueDate is not null, c);
            CaseLog.AddFor(db, c, "task_edited", user.UserId, time.GetUtcNow(), new { taskId = task.Id });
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
            CaseLog.AddFor(db, c, "task_skipped", user.UserId, now, new { taskId = task.Id });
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
            CaseLog.AddFor(db, c, "task_approved", user.UserId, now, new { taskId = task.Id });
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
            CaseLog.AddFor(db, c, "task_rejected", user.UserId, now, new { taskId = task.Id });
            await db.SaveChangesAsync(ct);
            return await mapper.One(task, ct);
        });
}

// ---- Виконання ----

public sealed record CompleteTaskCommand(Guid TaskId, string? Comment, Guid? FileId, string? WorkEmail, bool PaperOriginal = false) : ICommand<TaskDto>;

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
            // Обліковий запис (лише прийом): без робочого email задачу не закрити, email стає робочою адресою справи (прив'язка новачка).
            // Адреса, що вже стоїть в іншій активній справі, — помилка (інакше автоприв'язка не спрацює або прив'яже не того).
            var onboarding = c as OnboardingCase;
            var isAccount = onboarding is not null && task.Category == Categories.Account;
            if (isAccount)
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
            if (c is ExitCase) c.EnsureActive();

            var now = time.GetUtcNow();
            if (command.PaperOriginal)
            {
                DocumentRules.EnsureNotSubject(access, c);
                task.MarkPaperOriginal();
            }
            task.Complete(user.UserId!.Value, now, command.Comment);
            if (isAccount)
            {
                onboarding!.SetWorkEmail(command.WorkEmail!);
                db.Touch(onboarding);
            }
            CaseLog.AddFor(db, c, "task_done", user.UserId, now, new { taskId = task.Id, category = task.Category });
            await db.SaveChangesAsync(ct);
            return await mapper.One(task, ct);
        });
}

public sealed record UploadTaskFileCommand(Guid TaskId, Stream Content, string Name, string ContentType) : ICommand<TaskDto>;

internal sealed class UploadTaskFileHandler(OnboardingDbContext db, TaskAccess access, TaskMapper mapper, IFileStore files, ICurrentUser user, TimeProvider time)
    : ICommandHandler<UploadTaskFileCommand, TaskDto>
{
    public async Task<TaskDto> Handle(UploadTaskFileCommand command, CancellationToken ct)
    {
        var (task, c) = await access.LoadForDocument(command.TaskId, paper: false, ct);
        // Виняток — виконаний пункт-документ без документа: його додають і після закриття пункту чи справи (крім скасованої).
        if (!DocumentRules.CanAttachLate(task, c) && (!task.IsUnfinished || !c.IsActive)) throw new AppException("task_closed", "До закритої задачі файл не додається.", 409);
        var ownerType = task is ExitTask ? OnboardingFileOwner.ExitTask : OnboardingFileOwner.Task;
        var stored = await files.Save(new FileOwner(OnboardingFileOwner.Module, ownerType, task.Id),
            command.Content, command.Name, command.ContentType, ct);
        var previous = task.FileId;
        if (task.Status == TaskStatuses.Done) CaseLog.AddFor(db, c, "document_added", user.UserId, time.GetUtcNow(), new { taskId = task.Id, paper = false });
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

// ---- Документ виконаного пункту: паперовий оригінал ----

internal static class DocumentRules
{
    /// <summary>Виконаний пункт-документ без документа можна доповнити й після закриття справи; скасовану справу не чіпаємо.</summary>
    public static bool CanAttachLate(ChecklistTask task, ITaskCase c) => task.DocumentMissing && c switch
    {
        OnboardingCase onboarding => onboarding.Status != CaseStatuses.Cancelled,
        ExitCase exit => exit.Status != ExitStatuses.Cancelled,
        _ => false
    };

    /// <summary>Що оригінал лежить у кадровій службі, засвідчує не сам працівник справи: він додає файл або лишає позначку кадровику.</summary>
    public static void EnsureNotSubject(TaskAccess access, ITaskCase c)
    {
        if (access.IsSubject(c)) throw new ForbiddenException("Паперовий оригінал позначає кадрова служба. Додайте файл або закрийте пункт без нього.");
    }
}

public sealed record MarkPaperOriginalCommand(Guid TaskId) : ICommand<TaskDto>;

internal sealed class MarkPaperOriginalHandler(OnboardingDbContext db, TaskAccess access, TaskMapper mapper, ICurrentUser user, TimeProvider time)
    : ICommandHandler<MarkPaperOriginalCommand, TaskDto>
{
    public Task<TaskDto> Handle(MarkPaperOriginalCommand command, CancellationToken ct) =>
        Concurrency.Retry(db, async () =>
        {
            var (task, c) = await access.LoadForDocument(command.TaskId, paper: true, ct);
            if (!DocumentRules.CanAttachLate(task, c))
                throw new AppException("document_not_missing", "Документ цього пункту вже є, або пункт ще не виконано.", 409);
            DocumentRules.EnsureNotSubject(access, c);
            task.MarkPaperOriginal();
            CaseLog.AddFor(db, c, "document_added", user.UserId, time.GetUtcNow(), new { taskId = task.Id, paper = true });
            await db.SaveChangesAsync(ct);
            return await mapper.One(task, ct);
        });
}

// ---- Черга «Мої задачі» ----

public sealed record ListMyTasksQuery(string? Status, bool? Overdue, string? Cursor, int Limit) : IQuery<Page<QueueTaskDto>>;

/// <summary>
/// Черга «Мої задачі» обох процесів (прийом і звільнення): кожне джерело (<c>case_task</c>, <c>exit_task</c>) збирає свої перші
/// <c>limit + 1</c> рядків за keyset-курсором (id за спаданням, UUIDv7 порівнювані між таблицями), далі вони зливаються.
/// </summary>
internal sealed class ListMyTasksHandler(
    OnboardingDbContext db, ExecutorScopes executors, ICurrentUser user, IFeatureToggles toggles, TimeProvider time)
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
        Guid? after = query.Cursor is not null && Guid.TryParse(query.Cursor, out var parsed) ? parsed : null;
        bool Matches(ChecklistTask t, Guid departmentId)
        {
            var mine = me is not null && t.AssigneeUserId == me;
            var byRole = t.AssigneeKind == AssigneeKinds.Role && scopes.Any(s => s.Role == t.AssigneeRole && s.Scope.Allows(departmentId));
            return mine || byRole;
        }

        // Попередній відбір у SQL: ролі й підрозділи; точна пара «роль × область» перевіряється в пам'яті.
        var onboardingQuery = from t in db.Tasks.AsNoTracking()
                              join c in db.Cases.AsNoTracking() on t.CaseId equals c.Id
                              where t.Status == status && c.Status != CaseStatuses.Cancelled
                                    && ((t.AssigneeKind == AssigneeKinds.Role && t.AssigneeRole != null && roles.Contains(t.AssigneeRole)
                                         && (unrestricted || departments.Contains(c.DepartmentId)))
                                        || (me != null && t.AssigneeUserId == me))
                              select new { Task = t, Case = c };
        if (query.Overdue == true) onboardingQuery = onboardingQuery.Where(x => x.Task.DueDate < today);
        if (after is { } a1) onboardingQuery = onboardingQuery.Where(x => x.Task.Id.CompareTo(a1) < 0);

        var rows = new List<(Guid Id, QueueTaskDto Dto)>();
        foreach (var x in await Collect(onboardingQuery.OrderByDescending(x => x.Task.Id), x => Matches(x.Task, x.Case.DepartmentId), limit + 1, ct))
            rows.Add((x.Task.Id, Map(x.Task, x.Case, today)));

        if (await toggles.IsEnabled(OnboardingFeatureKeys.Offboarding, ct))
        {
            var exitQuery = from t in db.ExitTasks.AsNoTracking()
                            join c in db.ExitCases.AsNoTracking() on t.CaseId equals c.Id
                            where t.Status == status && c.Status != ExitStatuses.Cancelled
                                  && ((t.AssigneeKind == AssigneeKinds.Role && t.AssigneeRole != null && roles.Contains(t.AssigneeRole)
                                       && (unrestricted || departments.Contains(c.DepartmentId)))
                                      || (me != null && t.AssigneeUserId == me))
                            select new { Task = t, Case = c };
            if (query.Overdue == true) exitQuery = exitQuery.Where(x => x.Task.DueDate < today);
            if (after is { } a2) exitQuery = exitQuery.Where(x => x.Task.Id.CompareTo(a2) < 0);
            // Виконавець за роллю не виконує пунктів власної справи звільнення (як новачок не виконує пунктів ролей у своїй).
            foreach (var x in await Collect(exitQuery.OrderByDescending(x => x.Task.Id),
                         x => Matches(x.Task, x.Case.DepartmentId) && (x.Task.AssigneeKind != AssigneeKinds.Role || x.Case.LeaverUserId != me), limit + 1, ct))
                rows.Add((x.Task.Id, MapExit(x.Task, x.Case, today)));
        }

        var merged = rows.OrderByDescending(r => r.Id).ToList();
        var page = merged.Take(limit).ToList();
        return new Page<QueueTaskDto>(page.Select(r => r.Dto).ToList(), merged.Count > limit ? page[^1].Id.ToString() : null);
    }

    /// <summary>Перші <paramref name="take"/> рядків, що пройшли точну перевірку; кандидатів читає пачками.</summary>
    private static async Task<List<T>> Collect<T>(IQueryable<T> ordered, Func<T, bool> accept, int take, CancellationToken ct)
    {
        var result = new List<T>();
        var skip = 0;
        const int batchSize = 100;
        while (result.Count < take)
        {
            var batch = await ordered.Skip(skip).Take(batchSize).ToListAsync(ct);
            if (batch.Count == 0) break;
            skip += batch.Count;
            foreach (var x in batch)
            {
                if (!accept(x)) continue;
                result.Add(x);
                if (result.Count == take) break;
            }
            if (batch.Count < batchSize) break;
        }
        return result;
    }

    public static QueueTaskDto Map(CaseTask t, OnboardingCase c, DateOnly today) => new(
        t.Id, c.Id, t.Title, t.Description, t.Category, t.Phase, t.DueDate, CaseViews.IsOverdue(t, today), t.Status, c.NewcomerName,
        c.PositionName, c.DepartmentName, c.StartDate, c.WorkEmail, t.AssigneeRole, t.RequiresApproval, t.FileId, t.Comment)
    {
        DocumentRequired = t.DocumentRequired,
        DocumentMissing = DocumentRules.CanAttachLate(t, c)
    };

    /// <summary>
    /// Пункт звільнення в черзі: ПІБ, посада, підрозділ, останній день і сама задача; категорії, причини, рекомендації й анкет виконавець не
    /// бачить. <see cref="QueueTaskDto.StartDate"/> порожній, останній день — у <see cref="QueueTaskDto.LastDay"/>.
    /// </summary>
    public static QueueTaskDto MapExit(ExitTask t, ExitCase c, DateOnly today) => new(
        t.Id, c.Id, t.Title, t.Description, t.Category, t.Phase, t.DueDate, CaseViews.IsOverdue(t, today), t.Status, c.LeaverName,
        c.PositionName, c.DepartmentName, null, null, t.AssigneeRole, t.RequiresApproval, t.FileId, t.Comment)
    {
        Process = TemplateProcesses.Offboarding,
        DocumentRequired = t.DocumentRequired,
        DocumentMissing = DocumentRules.CanAttachLate(t, c),
        LastDay = c.LastDay
    };
}
