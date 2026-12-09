using FluentValidation;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Onboarding.Domain;
using Hrm.Modules.Onboarding.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Onboarding.Application;

public sealed record DecideProbationCommand(Guid CaseId, string Decision, DateOnly? NewEndDate, int? Readiness, string? Comment) : ICommand<CaseCardDto>;

internal sealed class DecideProbationValidator : AbstractValidator<DecideProbationCommand>
{
    public DecideProbationValidator()
    {
        RuleFor(x => x.Decision).Must(d => d is ProbationDecisions.Passed or ProbationDecisions.Extended or ProbationDecisions.TerminatedEarly)
            .WithMessage("Рішення: passed, extended або terminated_early.");
        // Готовність до самостійної роботи — явний вибір керівника для будь-якого рішення (значення за замовчуванням немає).
        RuleFor(x => x.Readiness).NotNull().InclusiveBetween(1, 5).WithMessage("Вкажіть готовність до самостійної роботи (1–5).");
        RuleFor(x => x.NewEndDate).NotNull().When(x => x.Decision == ProbationDecisions.Extended).WithMessage("Вкажіть нову дату кінця випробувального терміну.");
        RuleFor(x => x.NewEndDate).Null().When(x => x.Decision != ProbationDecisions.Extended).WithMessage("Нова дата потрібна лише для продовження.");
        RuleFor(x => x.Comment).MaximumLength(2000).WithMessage("Коментар не може бути довшим за 2000 символів.");
    }
}

/// <summary>
/// Рішення керівника по ВТ (БВ-5): пройшов / продовжити (в межах ліміту Settings) / завершити достроково. До позначки «наказ
/// оформлено» керівник може уточнити рішення того самого виду (готовність, коментар, нова дата продовження); змінити вид
/// рішення можна лише після того, як кадровик скине його (наслідки відкочуються, див. <see cref="ResetDecisionHandler"/>).
/// Кожне рішення ставить кадровику задачу «Оформити наказ» (вручну, поки немає 1С і DocNet).
/// </summary>
internal sealed class DecideProbationHandler(
    OnboardingDbContext db, CaseAccess access, CaseViews views, ISettings settings, ICurrentUser user, TimeProvider time)
    : ICommandHandler<DecideProbationCommand, CaseCardDto>
{
    public Task<CaseCardDto> Handle(DecideProbationCommand command, CancellationToken ct) =>
        Concurrency.Retry(db, async () =>
        {
            var c = await access.LoadAsManager(command.CaseId, ct);
            var me = user.UserId!.Value;
            var now = time.GetUtcNow();
            var today = Kyiv.Today(time);
            var latest = await Decisions.Latest(db, c.Id, ct);
            if (c.Status is CaseStatuses.Preboarding or CaseStatuses.Cancelled)
                throw new AppException("case_not_in_probation", "Рішення по випробувальному терміну ухвалюється після виходу.", 409);
            if (latest is { Acknowledged: true } && !c.IsActive)
                throw new AppException("decision_acknowledged", "Наказ за рішенням уже оформлено: змінити рішення не можна.", 409);
            if (c.StartDate is not { } start) throw new AppException("start_date_missing", "Не вказано дату виходу.", 409);
            var pending = latest is { Acknowledged: false } ? latest : null;
            if (pending is not null && pending.Decision != command.Decision)
                throw new AppException("decision_change_requires_reset",
                    "Рішення вже ухвалено й застосовано. Щоб ухвалити інше, попросіть кадровика скинути поточне рішення.", 409);

            // Кінець терміну до цього рішення: для уточнення ще не оформленого продовження — той, що був до нього.
            var baseEnd = pending is { Decision: ProbationDecisions.Extended } ? pending.PreviousEndDate : c.ProbationEndDate;
            if (command.Decision == ProbationDecisions.Extended)
            {
                var max = await settings.Get(OnboardingSettings.ProbationMaxDays, OnboardingSettings.DefaultProbationMaxDays, ct);
                var error = ProbationRules.ValidateExtension(start, baseEnd ?? start, command.NewEndDate!.Value, max);
                if (error is not null) throw new AppException("probation_extension_invalid", error);
            }

            var tasks = await db.Tasks.Where(t => t.CaseId == c.Id).ToListAsync(ct);
            ProbationDecision decision;
            if (pending is not null)
            {
                decision = pending;
                decision.Change(command.Decision, baseEnd, command.NewEndDate, command.Readiness, command.Comment, me, now);
            }
            else
            {
                decision = new ProbationDecision(c.Id, command.Decision, baseEnd, command.NewEndDate, command.Readiness, command.Comment, me, now);
                db.Decisions.Add(decision);
            }
            var effects = pending?.Effects() ?? new DecisionEffects(c.Status, c.ProbationEndDate, [], null);
            c.ApplyDecision(command.Decision, command.NewEndDate);
            db.Touch(c);
            var cancelled = effects.CancelledTasks.ToList();
            if (command.Decision == ProbationDecisions.TerminatedEarly)
                foreach (var task in tasks.Where(t => t.Id != decision.OrderTaskId))
                    if (task.Cancel() is { } previous) cancelled.Add(new CancelledTaskEffect(task.Id, previous));
            var checkpoint = effects.Checkpoint;
            if (command.Decision == ProbationDecisions.Extended) checkpoint = await MoveFinalCheckpoint(c, command.NewEndDate!.Value, checkpoint, ct);
            decision.SetEffects(effects with { CancelledTasks = cancelled, Checkpoint = checkpoint });

            // Кадровику: «Оформити наказ» (hr_document, вручну); при уточненні рішення — та сама задача, якщо ще відкрита.
            var order = decision.OrderTaskId is { } orderId ? tasks.FirstOrDefault(t => t.Id == orderId) : null;
            if (order is null || !order.IsUnfinished)
            {
                order = CaseTask.Create(c, null, Phases.Probation, Categories.HrDocument, "Оформити наказ за рішенням по випробувальному терміну",
                    "Внести рішення в 1С і DocNet вручну, прикріпити наказ і позначити «наказ оформлено».", AssigneeKinds.Role, "hr_admin",
                    null, today.AddDays(3), true, false, tasks.Select(t => t.SortOrder).DefaultIfEmpty(0).Max() + 1, null, today);
                db.Tasks.Add(order);
                decision.SetOrderTask(order.Id);
            }
            CaseLog.Add(db, c.Id, "decision", me, now, new { decision = command.Decision, newEndDate = command.NewEndDate });
            await db.SaveChangesAsync(ct);
            return await views.Card(c, ct);
        });

    /// <summary>
    /// Підсумкова точка (найбільший день) переноситься на нову дату кінця; закриту замінює нова. Повертає наслідок для скидання
    /// (перший перенос; повторне уточнення дати зберігає початковий стан).
    /// </summary>
    private async Task<CheckpointEffect?> MoveFinalCheckpoint(OnboardingCase c, DateOnly newEnd, CheckpointEffect? earlier, CancellationToken ct)
    {
        var checkpoints = await db.Checkpoints.Where(x => x.CaseId == c.Id).ToListAsync(ct);
        var final = checkpoints.OrderByDescending(x => x.Day).FirstOrDefault();
        if (final is null || c.StartDate is not { } start) return earlier;
        var day = Deadlines.DayNumber(start, newEnd);
        var grace = await settings.Get(OnboardingSettings.CheckpointGraceDays, OnboardingSettings.DefaultCheckpointGraceDays, ct);
        var status = CheckpointRules.StatusFor(CheckpointStatuses.Scheduled, newEnd, Kyiv.Today(time), grace);
        if (final.Status != CheckpointStatuses.Done)
        {
            var effect = earlier ?? new CheckpointEffect(final.Id, false, final.DueDate, final.Day, final.Status);
            final.Reschedule(newEnd, day, status);
            return effect;
        }
        var definition = await db.CheckpointDefinitions.AsNoTracking().FirstOrDefaultAsync(d => d.Id == final.DefinitionId, ct);
        if (definition is null) return earlier;
        var added = new Checkpoint(c.Id, definition, day, newEnd, status);
        db.Checkpoints.Add(added);
        return earlier ?? new CheckpointEffect(added.Id, true, newEnd, day, status);
    }
}

internal static class Decisions
{
    /// <summary>Чинне рішення справи: останнє, не скинуте кадровиком.</summary>
    public static Task<ProbationDecision?> Latest(OnboardingDbContext db, Guid caseId, CancellationToken ct) =>
        db.Decisions.Where(d => d.CaseId == caseId && d.RevokedAt == null).OrderByDescending(d => d.Id).FirstOrDefaultAsync(ct);
}

public sealed record AcknowledgeDecisionCommand(Guid CaseId, Guid? FileId) : ICommand<CaseCardDto>;

/// <summary>«Наказ оформлено»: кадровик справи (<c>onboarding.case.manage</c>) з дозволом і областю <c>onboarding.probation.ack</c>.</summary>
internal sealed class AcknowledgeDecisionHandler(
    OnboardingDbContext db, CaseAccess access, CaseViews views, ICurrentUser user, IDataScope scope, TimeProvider time)
    : ICommandHandler<AcknowledgeDecisionCommand, CaseCardDto>
{
    public Task<CaseCardDto> Handle(AcknowledgeDecisionCommand command, CancellationToken ct) =>
        Concurrency.Retry(db, async () =>
        {
            var c = await access.LoadForManage(command.CaseId, ct);
            if (!(await scope.DepartmentIds(OnboardingPermissions.ProbationAck, ct)).Allows(c.DepartmentId)) throw CaseAccess.NotFound();
            var decision = await Decisions.Latest(db, c.Id, ct)
                ?? throw new NotFoundException("decision_not_found", "Рішення по випробувальному терміну ще не ухвалено.");
            var order = decision.OrderTaskId is { } id ? await db.Tasks.FirstOrDefaultAsync(t => t.Id == id, ct) : null;
            if (command.FileId is { } fileId && order?.FileId != fileId)
                throw new AppException("file_not_attached", "Файл не завантажено до задачі «Оформити наказ».");
            var now = time.GetUtcNow();
            decision.Acknowledge(user.UserId!.Value, now, command.FileId);
            if (order is { Status: TaskStatuses.Open }) order.Complete(user.UserId.Value, now, null);
            CaseLog.Add(db, c.Id, "decision_ack", user.UserId, now, new { decision = decision.Decision });
            await db.SaveChangesAsync(ct);
            return await views.Card(c, ct);
        });
}

public sealed record ResetDecisionCommand(Guid CaseId) : ICommand<CaseCardDto>;

/// <summary>
/// Кадровик скидає ще не оформлене рішення по ВТ: статус справи й кінець ВТ повертаються, задачі, скасовані достроковим
/// завершенням, — у попередній статус, підсумкова точка — на попередню дату (додана замість закритої — видаляється, якщо до
/// неї ще немає відповідей), задача «Оформити наказ» скасовується. Рішення лишається в історії як скинуте.
/// </summary>
internal sealed class ResetDecisionHandler(OnboardingDbContext db, CaseAccess access, CaseViews views, ICurrentUser user, TimeProvider time)
    : ICommandHandler<ResetDecisionCommand, CaseCardDto>
{
    public Task<CaseCardDto> Handle(ResetDecisionCommand command, CancellationToken ct) =>
        Concurrency.Retry(db, async () =>
        {
            var c = await access.LoadForManage(command.CaseId, ct);
            var decision = await Decisions.Latest(db, c.Id, ct)
                ?? throw new NotFoundException("decision_not_found", "Рішення по випробувальному терміну ще не ухвалено.");
            var now = time.GetUtcNow();
            decision.Revoke(user.UserId!.Value, now);
            var effects = decision.Effects();
            c.RevertDecision(effects.PreviousStatus, effects.PreviousEndDate);
            db.Touch(c);
            var tasks = await db.Tasks.Where(t => t.CaseId == c.Id).ToListAsync(ct);
            foreach (var effect in effects.CancelledTasks)
                tasks.FirstOrDefault(t => t.Id == effect.TaskId)?.Restore(effect.PreviousStatus);
            if (decision.OrderTaskId is { } orderId) tasks.FirstOrDefault(t => t.Id == orderId)?.Cancel();
            if (effects.Checkpoint is { } cp && await db.Checkpoints.FirstOrDefaultAsync(x => x.Id == cp.CheckpointId, ct) is { } checkpoint)
            {
                if (!cp.Added) checkpoint.RestoreSchedule(cp.PreviousDue, cp.PreviousDay, cp.PreviousStatus);
                else if (!await db.Responses.AnyAsync(r => r.CheckpointId == checkpoint.Id, ct)) db.Checkpoints.Remove(checkpoint);
            }
            CaseLog.Add(db, c.Id, "decision_reset", user.UserId, now, new { decision = decision.Decision });
            await db.SaveChangesAsync(ct);
            return await views.Card(c, ct);
        });
}
