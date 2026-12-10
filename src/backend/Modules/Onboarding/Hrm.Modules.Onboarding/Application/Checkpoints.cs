using System.Text.Json;
using FluentValidation;
using FluentValidation.Results;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Onboarding.Domain;
using Hrm.Modules.Onboarding.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Onboarding.Application;

/// <summary>Перевірка відповідей анкети за шаблоном: ключі, обов'язковість, типи (scale5 — ціле 1–5, yes_no — булеве, text — рядок).</summary>
internal static class FormAnswers
{
    public const int MaxText = 2000;

    public static void Validate(FormTemplate form, JsonElement answers, IReadOnlySet<string>? reasonCodes = null)
    {
        var failures = new List<ValidationFailure>();
        var questions = form.Questions();
        if (answers.ValueKind != JsonValueKind.Object)
            throw new ValidationException([new ValidationFailure("answers", "Відповіді мають бути об'єктом «питання: відповідь».")]);
        var known = questions.Select(q => q.Key).ToHashSet();
        foreach (var property in answers.EnumerateObject())
            if (!known.Contains(property.Name)) failures.Add(new ValidationFailure($"answers.{property.Name}", "Невідоме питання анкети."));
        foreach (var question in questions)
        {
            if (!answers.TryGetProperty(question.Key, out var value) || value.ValueKind == JsonValueKind.Null)
            {
                if (question.Required) failures.Add(new ValidationFailure($"answers.{question.Key}", "Відповідь обов'язкова."));
                continue;
            }
            var ok = question.Type switch
            {
                QuestionTypes.Scale5 => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n) && n is >= 1 and <= 5,
                QuestionTypes.YesNo => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                QuestionTypes.Reason => value.ValueKind == JsonValueKind.String && reasonCodes is not null && reasonCodes.Contains(value.GetString()!),
                QuestionTypes.Text => value.ValueKind == JsonValueKind.String && value.GetString()!.Length <= MaxText
                                      && (!question.Required || !string.IsNullOrWhiteSpace(value.GetString())),
                _ => false
            };
            if (!ok) failures.Add(new ValidationFailure($"answers.{question.Key}", question.Type switch
            {
                QuestionTypes.Scale5 => "Оцінка — ціле число від 1 до 5.",
                QuestionTypes.YesNo => "Відповідь — так чи ні.",
                QuestionTypes.Reason => "Оберіть причину зі списку.",
                _ => $"Текст — до {MaxText} символів."
            }));
        }
        if (failures.Count > 0) throw new ValidationException(failures);
    }
}

internal static class CheckpointCompletion
{
    /// <summary>Точка закрита, коли всі анкети заповнені й зустріч (якщо є) відбулася; пропущену теж можна закрити пізніше.</summary>
    public static async Task Refresh(OnboardingDbContext db, Checkpoint checkpoint, CancellationToken ct)
    {
        if (checkpoint.Status == CheckpointStatuses.Done) return;
        var submitted = await db.Responses.Where(r => r.CheckpointId == checkpoint.Id).Select(r => r.FormCode).ToListAsync(ct);
        // Відповіді, додані в цій транзакції, ще не в БД.
        submitted.AddRange(db.ChangeTracker.Entries<FormResponse>().Where(e => e.State == EntityState.Added && e.Entity.CheckpointId == checkpoint.Id)
            .Select(e => e.Entity.FormCode));
        if (CheckpointRules.IsDone(checkpoint.Forms, submitted, checkpoint.MeetingWith is not null, checkpoint.MeetingHeldAt is not null))
            checkpoint.SetStatus(CheckpointStatuses.Done);
    }
}

// ---- Точки справи ----

public sealed record GetCheckpointsQuery(Guid CaseId) : IQuery<IReadOnlyList<CheckpointDto>>;

internal sealed class GetCheckpointsHandler(CaseAccess access, CaseViews views) : IQueryHandler<GetCheckpointsQuery, IReadOnlyList<CheckpointDto>>
{
    public async Task<IReadOnlyList<CheckpointDto>> Handle(GetCheckpointsQuery query, CancellationToken ct)
    {
        var c = await access.Load(query.CaseId, OnboardingPermissions.CaseRead, ct);
        return await views.Checkpoints(c.Id, ct);
    }
}

public sealed record MarkMeetingCommand(Guid CheckpointId, DateTimeOffset HeldAt, string? Comment) : ICommand<CheckpointDto>;

internal sealed class MarkMeetingValidator : AbstractValidator<MarkMeetingCommand>
{
    public MarkMeetingValidator() =>
        RuleFor(x => x.Comment).MaximumLength(1000).WithMessage("Коментар не може бути довшим за 1000 символів.");
}

internal sealed class MarkMeetingHandler(OnboardingDbContext db, CaseAccess access, CaseViews views, ICurrentUser user, TimeProvider time)
    : ICommandHandler<MarkMeetingCommand, CheckpointDto>
{
    public Task<CheckpointDto> Handle(MarkMeetingCommand command, CancellationToken ct) =>
        Concurrency.Retry(db, async () =>
        {
            var checkpoint = await db.Checkpoints.FirstOrDefaultAsync(x => x.Id == command.CheckpointId, ct);
            var c = checkpoint is null ? null : await db.Cases.FirstOrDefaultAsync(x => x.Id == checkpoint.CaseId, ct);
            // Зустріч позначає наставник чи керівник справи; чужа точка — 404.
            if (checkpoint is null || c is null || !(access.IsMentor(c) || access.IsManager(c)))
                throw new NotFoundException("checkpoint_not_found", "Контрольну точку не знайдено.");
            var now = time.GetUtcNow();
            if (command.HeldAt > now.AddMinutes(5)) throw new AppException("meeting_in_future", "Зустріч ще не відбулася: дата в майбутньому.");
            if (checkpoint.MeetingWith is null) throw new AppException("no_meeting", "У цій точці зустрічі немає.", 409);
            if (checkpoint.Status == CheckpointStatuses.Scheduled || c.Status == CaseStatuses.Preboarding || c.Status == CaseStatuses.Cancelled)
                throw new AppException("checkpoint_not_due", "Точка ще не настала.", 409);
            checkpoint.HoldMeeting(command.HeldAt, user.UserId!.Value, command.Comment);
            await CheckpointCompletion.Refresh(db, checkpoint, ct);
            CaseLog.Add(db, c.Id, "meeting_held", user.UserId, now, new { checkpointId = checkpoint.Id, day = checkpoint.Day });
            await db.SaveChangesAsync(ct);
            return (await views.Checkpoints(c.Id, ct)).First(x => x.Id == checkpoint.Id);
        });
}

// ---- Анкети ----

public sealed record GetFormQuery(string Code) : IQuery<FormDto>;

internal sealed class GetFormHandler(OnboardingDbContext db) : IQueryHandler<GetFormQuery, FormDto>
{
    public async Task<FormDto> Handle(GetFormQuery query, CancellationToken ct)
    {
        var form = await db.Forms.AsNoTracking().Where(f => f.Code == query.Code && f.Active).OrderByDescending(f => f.Version).FirstOrDefaultAsync(ct)
            ?? throw new NotFoundException("form_not_found", "Анкету не знайдено.");
        return new FormDto(form.Code, form.Version, form.Title, form.Respondent,
            form.Questions().Select(q => new FormQuestionDto(q.Key, q.Text, q.Type, q.Required)).ToList());
    }
}

public sealed record SubmitResponseCommand(Guid CheckpointId, string FormCode, JsonElement Answers, string? Comment, bool OnPaper) : ICommand<CheckpointDto>;

internal sealed class SubmitResponseValidator : AbstractValidator<SubmitResponseCommand>
{
    public SubmitResponseValidator()
    {
        RuleFor(x => x.FormCode).NotEmpty().MaximumLength(64).WithMessage("Вкажіть код анкети.");
        RuleFor(x => x.Comment).MaximumLength(2000).WithMessage("Коментар не може бути довшим за 2000 символів.");
    }
}

internal sealed class SubmitResponseHandler(
    OnboardingDbContext db, CaseAccess access, CaseViews views, ICurrentUser user, ISettings settings, TimeProvider time)
    : ICommandHandler<SubmitResponseCommand, CheckpointDto>
{
    public Task<CheckpointDto> Handle(SubmitResponseCommand command, CancellationToken ct) =>
        Concurrency.Retry(db, async () =>
        {
            var checkpoint = await db.Checkpoints.FirstOrDefaultAsync(x => x.Id == command.CheckpointId, ct);
            var c = checkpoint is null ? null : await db.Cases.FirstOrDefaultAsync(x => x.Id == checkpoint.CaseId, ct);
            if (checkpoint is null || c is null) throw new NotFoundException("checkpoint_not_found", "Контрольну точку не знайдено.");
            if (!checkpoint.Forms.Contains(command.FormCode))
                throw new AppException("form_not_in_checkpoint", "Ця анкета не передбачена в цій точці.");
            var form = await db.Forms.AsNoTracking().Where(f => f.Code == command.FormCode && f.Active).OrderByDescending(f => f.Version).FirstOrDefaultAsync(ct)
                ?? throw new NotFoundException("form_not_found", "Анкету не знайдено.");
            var me = user.UserId ?? throw new ForbiddenException();

            // Хто може відповісти: сам респондент; паперову анкету працівника вносить лише кадровик (на паперовому режимі справи).
            Guid author;
            Guid? enteredBy = null;
            if (command.OnPaper)
            {
                if (form.Respondent != Respondents.Employee)
                    throw new AppException("paper_not_allowed", "На папері заповнюється лише анкета працівника.");
                if (!await access.CanManage(c, ct)) throw new NotFoundException("checkpoint_not_found", "Контрольну точку не знайдено.");
                if (!c.PaperMode) throw new AppException("paper_mode_off", "Паперовий режим не ввімкнено для цієї справи.", 409);
                author = c.NewcomerUserId ?? me;
                enteredBy = me;
            }
            else
            {
                var allowed = form.Respondent switch
                {
                    Respondents.Employee => access.IsNewcomer(c),
                    Respondents.Manager => access.IsManager(c),
                    Respondents.Mentor => access.IsMentor(c),
                    _ => false
                };
                if (!allowed) throw new NotFoundException("checkpoint_not_found", "Контрольну точку не знайдено.");
                author = me;
            }
            if (c.Status is CaseStatuses.Preboarding or CaseStatuses.Cancelled || checkpoint.Status == CheckpointStatuses.Scheduled)
                throw new AppException("checkpoint_not_due", "Точка ще не настала.", 409);

            FormAnswers.Validate(form, command.Answers);
            var now = time.GetUtcNow();
            var answers = command.Answers.GetRawText();
            var existing = await db.Responses.FirstOrDefaultAsync(r => r.CheckpointId == checkpoint.Id && r.FormCode == form.Code, ct);
            if (existing is null)
            {
                db.Responses.Add(new FormResponse(c.Id, checkpoint.Id, form, author, enteredBy, command.OnPaper, answers, command.Comment, now));
            }
            else
            {
                // Правка — лише автором до кінця дня точки + grace.
                var grace = await settings.Get(OnboardingSettings.CheckpointGraceDays, OnboardingSettings.DefaultCheckpointGraceDays, ct);
                var editor = existing.EnteredByUserId ?? existing.AuthorUserId;
                if (editor != me || Kyiv.Today(time) > checkpoint.DueDate.AddDays(grace))
                    throw new AppException("response_exists", "Анкету вже заповнено; правка можлива лише автором до кінця строку точки.", 409);
                existing.Replace(answers, command.Comment, now);
            }
            db.Touch(checkpoint);
            await CheckpointCompletion.Refresh(db, checkpoint, ct);
            CaseLog.Add(db, c.Id, "response_submitted", me, now, new { checkpointId = checkpoint.Id, formCode = form.Code, onPaper = command.OnPaper });
            await db.SaveChangesAsync(ct);
            return (await views.Checkpoints(c.Id, ct)).First(x => x.Id == checkpoint.Id);
        });
}

// ---- Перегляд відповідей (журналюється) ----

public sealed record GetFeedbackQuery(Guid CaseId) : IQuery<FeedbackDto>;

internal sealed class GetFeedbackHandler(OnboardingDbContext db, CaseAccess access, IAccessDirectory directory, IAccessLog log)
    : IQueryHandler<GetFeedbackQuery, FeedbackDto>
{
    public async Task<FeedbackDto> Handle(GetFeedbackQuery query, CancellationToken ct)
    {
        var c = await access.Load(query.CaseId, OnboardingPermissions.CaseRead, ct);
        // Виконавцям, рекрутеру й новачку відповіді не віддаються: для них справа «не існує».
        if (!await access.CanSeeFeedback(c, ct)) throw CaseAccess.NotFound();
        var responses = await db.Responses.AsNoTracking().Where(r => r.CaseId == c.Id).OrderBy(r => r.SubmittedAt).ToListAsync(ct);
        var decisions = await db.Decisions.AsNoTracking().Where(d => d.CaseId == c.Id).OrderBy(d => d.Id).ToListAsync(ct);
        var days = (await db.Checkpoints.AsNoTracking().Where(x => x.CaseId == c.Id).Select(x => new { x.Id, x.Day }).ToListAsync(ct)).ToDictionary(x => x.Id, x => x.Day);
        var users = await UserNames.Load(directory, responses.Select(r => (Guid?)r.AuthorUserId).Concat(decisions.Select(d => (Guid?)d.DecidedBy)), ct);
        await log.Record("onboarding_case", c.Id, AccessActions.FeedbackRead, ct);
        return new FeedbackDto(
            responses.Select(r => new ResponseDto(r.Id, r.CheckpointId, days.GetValueOrDefault(r.CheckpointId), r.FormCode, r.FormVersion, r.Respondent,
                r.AuthorUserId, users.TryGetValue(r.AuthorUserId, out var a) ? a.Name : null, r.OnPaper, r.EnteredByUserId,
                CaseViews.ParseObject(r.AnswersJson), r.Comment, r.SubmittedAt)).ToList(),
            decisions.Select(d => new ProbationDecisionDto(d.Id, d.Decision, d.PreviousEndDate, d.NewEndDate, d.Readiness, d.Comment, d.DecidedBy,
                users.TryGetValue(d.DecidedBy, out var u) ? u.Name : null, d.DecidedAt, d.Acknowledged, d.HrAckAt, d.HrAckFileId, d.OrderTaskId,
                d.RevokedAt)).ToList());
    }
}
