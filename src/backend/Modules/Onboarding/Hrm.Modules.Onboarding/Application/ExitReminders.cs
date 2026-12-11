using FluentValidation;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Onboarding.Domain;
using Hrm.Modules.Onboarding.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Onboarding.Application;

/// <summary>
/// «Нагадати виконавцям» (TDD «API для інтерфейсу», розділ 1): ручне нагадування виконавцям відкритих пунктів обхідного листа справи,
/// усіх або за <paramref name="TaskIds"/>. Лише кадровик справи (<c>offboarding.case.manage</c> в області підрозділу; чужа справа — 404).
/// </summary>
public sealed record RemindExitAssigneesCommand(Guid Id, IReadOnlyList<Guid>? TaskIds) : ICommand<ExitReminderResultDto>;

internal sealed class RemindExitAssigneesValidator : AbstractValidator<RemindExitAssigneesCommand>
{
    public const int MaxTaskIds = 100;

    public RemindExitAssigneesValidator()
    {
        RuleFor(x => x.TaskIds).Must(ids => ids is null || ids.Count <= MaxTaskIds).WithMessage($"Не більше {MaxTaskIds} пунктів за раз.");
        RuleFor(x => x.TaskIds).Must(ids => ids is null || ids.All(i => i != Guid.Empty)).WithMessage("Некоректний ідентифікатор пункту.");
    }
}

internal sealed class RemindExitAssigneesHandler(
    OnboardingDbContext db, ExitAccess access, IAccessDirectory directory, ISettings settings, TimeProvider time)
    : ICommandHandler<RemindExitAssigneesCommand, ExitReminderResultDto>
{
    public async Task<ExitReminderResultDto> Handle(RemindExitAssigneesCommand command, CancellationToken ct)
    {
        return await Concurrency.Retry(db, () => Remind(command, ct));
    }

    private async Task<ExitReminderResultDto> Remind(RemindExitAssigneesCommand command, CancellationToken ct)
    {
        var c = await access.LoadForManage(command.Id, ct);
        c.EnsureActive();
        var now = time.GetUtcNow();
        var hours = await OffboardingSettings.ReadRemindCooldownHours(settings, ct);
        if (c.LastRemindedAt is { } last && last.AddHours(hours) > now)
        {
            var wait = (int)Math.Ceiling((last.AddHours(hours) - now).TotalSeconds);
            throw new AppException("remind_rate_limited",
                $"Нагадування цій справі вже надсилали. Наступне можна надіслати не раніше ніж через {hours} год після попереднього.", 429,
                new Dictionary<string, object?> { ["nextAllowedAt"] = last.AddHours(hours), ["retryAfterSeconds"] = wait })
            {
                RetryAfterSeconds = wait
            };
        }

        var all = await db.ExitTasks.AsNoTracking().Where(t => t.CaseId == c.Id).ToListAsync(ct);
        var selected = all;
        if (command.TaskIds is { Count: > 0 } ids)
        {
            var wanted = ids.ToHashSet();
            var known = all.Select(t => t.Id).ToHashSet();
            // Чужий пункт не відрізняється від неіснуючого: 422 без побічних ефектів і без підказки, де він.
            if (wanted.Any(w => !known.Contains(w)))
                throw new AppException("remind_task_unknown", "Серед пунктів є такі, що не належать цій справі.");
            selected = all.Where(t => wanted.Contains(t.Id)).ToList();
        }

        var open = selected.Where(t => t.Status == TaskStatuses.Open).ToList();
        var skippedNotOpen = selected.Count - open.Count;

        var targets = new List<OffboardingReminderTarget>();
        var groups = new List<ExitReminderAssigneeDto>();
        var roleCounts = new Dictionary<string, int>();
        var recipientIds = new HashSet<Guid>();
        var skippedNoRecipient = 0;
        var names = await UserNames.Load(directory, open.Select(t => t.AssigneeUserId), ct);
        // Вимкнений обліковий запис (керівник чи працівник після останнього дня) не рахуємо адресатом: сповіщення йому не піде.
        var activeUsers = (await directory.GetActiveUsers(open.Where(t => t.AssigneeKind != AssigneeKinds.Role && t.AssigneeUserId != null)
            .Select(t => t.AssigneeUserId!.Value).Distinct().ToList(), ct)).Select(u => u.UserId).ToHashSet();

        foreach (var group in open.GroupBy(t => (t.AssigneeKind, Role: t.AssigneeKind == AssigneeKinds.Role ? t.AssigneeRole : null,
                     User: t.AssigneeKind == AssigneeKinds.Role ? null : t.AssigneeUserId)))
        {
            var (kind, role, user) = group.Key;
            var count = group.Count();
            int recipients;
            if (kind == AssigneeKinds.Role && role is not null)
            {
                // Працівник, що звільняється, не отримує нагадувань за пунктами, які не його (навіть якщо має ту саму роль).
                var members = (await directory.FindUsersByRole(role, c.DepartmentId, ct)).Where(u => c.LeaverUserId is null || u.UserId != c.LeaverUserId).ToList();
                recipients = members.Count;
                foreach (var m in members) recipientIds.Add(m.UserId);
            }
            else if (user is { } id && activeUsers.Contains(id) && (kind == AssigneeKinds.Leaver || id != c.LeaverUserId))
            {
                recipients = 1;
                recipientIds.Add(id);
            }
            else recipients = 0;

            if (recipients == 0)
            {
                skippedNoRecipient += count;
                continue;
            }
            targets.AddRange(group.Select(t => new OffboardingReminderTarget(t.Id, t.AssigneeKind, t.AssigneeRole, t.AssigneeUserId)));
            groups.Add(new ExitReminderAssigneeDto(kind, role, user, user is { } u && names.TryGetValue(u, out var n) ? n.Name : null, count, recipients));
        }

        if (targets.Count == 0)
            throw new AppException("remind_nothing_to_send", "Немає відкритих пунктів із виконавцем, яким можна надіслати нагадування.", 409);

        var reminderId = Guid.CreateVersion7();
        c.RemindAssignees(now, reminderId, targets);
        // Лише id й кількості: без назв пунктів, ПІБ і причин.
        ExitLog.Add(db, c.Id, "assignees_reminded", access.Me, now, new
        {
            reminderId, tasks = targets.Select(t => t.TaskId).ToList(), assignees = groups.Count, recipients = recipientIds.Count, skippedNotOpen, skippedNoRecipient
        });
        await db.SaveChangesAsync(ct);
        return new ExitReminderResultDto(reminderId, now, now.AddHours(hours), targets.Count, groups.Count, recipientIds.Count, skippedNotOpen,
            skippedNoRecipient, groups.OrderBy(g => g.Kind).ThenBy(g => g.Role).ToList());
    }
}
