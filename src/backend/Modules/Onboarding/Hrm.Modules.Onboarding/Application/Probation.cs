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
        RuleFor(x => x.Readiness).InclusiveBetween(1, 5).When(x => x.Readiness is not null).WithMessage("Готовність — від 1 до 5.");
        RuleFor(x => x.Readiness).NotNull().When(x => x.Decision == ProbationDecisions.Passed)
            .WithMessage("Вкажіть готовність до самостійної роботи (1–5).");
        RuleFor(x => x.NewEndDate).NotNull().When(x => x.Decision == ProbationDecisions.Extended).WithMessage("Вкажіть нову дату кінця випробувального терміну.");
        RuleFor(x => x.NewEndDate).Null().When(x => x.Decision != ProbationDecisions.Extended).WithMessage("Нова дата потрібна лише для продовження.");
        RuleFor(x => x.Comment).MaximumLength(2000).WithMessage("Коментар не може бути довшим за 2000 символів.");
    }
}

/// <summary>
/// Рішення керівника по ВТ (БВ-5): пройшов / продовжити (в межах ліміту Settings) / завершити достроково. Рішення можна змінити
/// до позначки «наказ оформлено»; кожне рішення ставить кадровику задачу «Оформити наказ» (вручну, поки немає 1С і DocNet).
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
            var latest = await db.Decisions.Where(d => d.CaseId == c.Id).OrderByDescending(d => d.Id).FirstOrDefaultAsync(ct);
            if (c.Status is CaseStatuses.Preboarding or CaseStatuses.Cancelled)
                throw new AppException("case_not_in_probation", "Рішення по випробувальному терміну ухвалюється після виходу.", 409);
            if (latest is { Acknowledged: true } && !c.IsActive)
                throw new AppException("decision_acknowledged", "Наказ за рішенням уже оформлено: змінити рішення не можна.", 409);
            if (c.StartDate is not { } start) throw new AppException("start_date_missing", "Не вказано дату виходу.", 409);

            // Кінець терміну до цього рішення: для зміни ще не оформленого продовження — той, що був до нього.
            var baseEnd = latest is { Decision: ProbationDecisions.Extended, Acknowledged: false } && latest.PreviousEndDate is { } previous
                ? previous : c.ProbationEndDate;
            if (command.Decision == ProbationDecisions.Extended)
            {
                var max = await settings.Get(OnboardingSettings.ProbationMaxDays, OnboardingSettings.DefaultProbationMaxDays, ct);
                var error = ProbationRules.ValidateExtension(start, baseEnd ?? start, command.NewEndDate!.Value, max);
                if (error is not null) throw new AppException("probation_extension_invalid", error);
            }
            if (baseEnd != c.ProbationEndDate) c.SetSchedule(c.StartDate, c.FirstDayTime, c.WorkAddress, c.MeetBy, baseEnd);

            ProbationDecision decision;
            if (latest is { Acknowledged: false })
            {
                decision = latest;
                decision.Change(command.Decision, baseEnd, command.NewEndDate, command.Readiness, command.Comment, me, now);
            }
            else
            {
                decision = new ProbationDecision(c.Id, command.Decision, baseEnd, command.NewEndDate, command.Readiness, command.Comment, me, now);
                db.Decisions.Add(decision);
            }
            c.ApplyDecision(command.Decision, command.NewEndDate);
            db.Touch(c);
            var tasks = await db.Tasks.Where(t => t.CaseId == c.Id).ToListAsync(ct);
            if (command.Decision == ProbationDecisions.TerminatedEarly)
                foreach (var task in tasks.Where(t => t.Id != decision.OrderTaskId)) task.Cancel();
            if (command.Decision == ProbationDecisions.Extended) await MoveFinalCheckpoint(c, command.NewEndDate!.Value, ct);

            // Кадровику: «Оформити наказ» (hr_document, вручну); при зміні рішення — та сама задача, якщо ще відкрита.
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

    /// <summary>Підсумкова точка (найбільший день) переноситься на нову дату кінця; закриту замінює нова.</summary>
    private async Task MoveFinalCheckpoint(OnboardingCase c, DateOnly newEnd, CancellationToken ct)
    {
        var checkpoints = await db.Checkpoints.Where(x => x.CaseId == c.Id).ToListAsync(ct);
        var final = checkpoints.OrderByDescending(x => x.Day).FirstOrDefault();
        if (final is null || c.StartDate is not { } start) return;
        var day = Deadlines.DayNumber(start, newEnd);
        var grace = await settings.Get(OnboardingSettings.CheckpointGraceDays, OnboardingSettings.DefaultCheckpointGraceDays, ct);
        var status = CheckpointRules.StatusFor(CheckpointStatuses.Scheduled, newEnd, Kyiv.Today(time), grace);
        if (final.Status != CheckpointStatuses.Done) final.Reschedule(newEnd, day, status);
        else
        {
            var definition = await db.CheckpointDefinitions.AsNoTracking().FirstOrDefaultAsync(d => d.Id == final.DefinitionId, ct);
            if (definition is not null) db.Checkpoints.Add(new Checkpoint(c.Id, definition, day, newEnd, status));
        }
    }
}

public sealed record AcknowledgeDecisionCommand(Guid CaseId, Guid? FileId) : ICommand<CaseCardDto>;

internal sealed class AcknowledgeDecisionHandler(
    OnboardingDbContext db, CaseViews views, ICurrentUser user, IDataScope scope, TimeProvider time)
    : ICommandHandler<AcknowledgeDecisionCommand, CaseCardDto>
{
    public Task<CaseCardDto> Handle(AcknowledgeDecisionCommand command, CancellationToken ct) =>
        Concurrency.Retry(db, async () =>
        {
            var c = await db.Cases.FirstOrDefaultAsync(x => x.Id == command.CaseId, ct);
            if (c is null || !(await scope.DepartmentIds(OnboardingPermissions.ProbationAck, ct)).Allows(c.DepartmentId)) throw CaseAccess.NotFound();
            var decision = await db.Decisions.Where(d => d.CaseId == c.Id).OrderByDescending(d => d.Id).FirstOrDefaultAsync(ct)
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
