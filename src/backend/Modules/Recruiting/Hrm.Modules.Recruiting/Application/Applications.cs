using System.Text.Json;
using FluentValidation;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Notifications.Contracts;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Modules.Recruiting.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Recruiting.Application;

// ---- Заявка кандидата на вакансію ----

public sealed record ApplyCandidateCommand(Guid VacancyId, Guid CandidateId, bool SendLetter) : ICommand<ApplicationDto>;

internal sealed class ApplyCandidateHandler(
    RecruitingDbContext db, Visibility visibility, ICurrentUser user, TimeProvider time)
    : ICommandHandler<ApplyCandidateCommand, ApplicationDto>
{
    public async Task<ApplicationDto> Handle(ApplyCandidateCommand command, CancellationToken ct)
    {
        var vacancy = await visibility.Vacancy(command.VacancyId, RecruitingPermissions.CandidateWrite, ct);
        var candidate = await visibility.Candidate(command.CandidateId, RecruitingPermissions.CandidateWrite, ct);
        if (!vacancy.IsOpen) throw new AppException("vacancy_closed", "Вакансію закрито: додати кандидата неможливо.", 409);
        if (candidate.MergedIntoId is not null)
            throw new AppException("candidate_already_merged", "Кандидата об'єднано з іншим записом: оберіть основний запис.", 409);
        if (await db.Applications.AnyAsync(a => a.CandidateId == candidate.Id && a.VacancyId == vacancy.Id, ct))
            throw new AppException("application_exists", "Кандидат уже доданий на цю вакансію.", 409);

        var first = await db.Stages.AsNoTracking().Where(s => s.IsActive && !s.IsTerminal).OrderBy(s => s.SortOrder).FirstAsync(ct);
        var now = time.GetUtcNow();
        var application = JobApplication.Start(candidate.Id, vacancy, user.UserId);
        var transition = application.MoveTo(first, null, now, user.UserId, null, command.SendLetter, null,
            await Context.For(db, vacancy, candidate.Email is not null, ct));
        db.Applications.Add(application);
        db.Transitions.Add(transition);
        await db.SaveChangesAsync(ct);
        return application.ToDto(now, first.Name);
    }
}

internal static class Context
{
    /// <summary>Керівник, якому йдуть сповіщення, — автор заявки на підбір цієї вакансії.</summary>
    public static async Task<StageChangeContext> For(RecruitingDbContext db, Vacancy vacancy, bool candidateHasEmail, CancellationToken ct)
    {
        var author = await db.Requisitions.AsNoTracking().Where(r => r.Id == vacancy.RequisitionId).Select(r => r.CreatedBy).FirstOrDefaultAsync(ct);
        return new StageChangeContext(vacancy.Title, vacancy.DepartmentName, author, candidateHasEmail);
    }
}

// ---- Переміщення між етапами ----

public sealed record MoveApplicationCommand(Guid Id, string Stage, string? Comment, bool SendLetter, string? RejectReason)
    : ICommand<ApplicationDto>;

internal sealed class MoveApplicationValidator : AbstractValidator<MoveApplicationCommand>
{
    public MoveApplicationValidator()
    {
        RuleFor(x => x.Stage).NotEmpty().WithMessage("Вкажіть етап.");
        RuleFor(x => x.Comment).MaximumLength(2000).WithMessage("Коментар не може бути довшим за 2000 символів.");
        RuleFor(x => x.RejectReason).MaximumLength(1000).WithMessage("Причина не може бути довшою за 1000 символів.");
        RuleFor(x => x.RejectReason).NotEmpty().When(x => x.Stage == StageCodes.Rejected).WithMessage("Вкажіть причину відмови.");
    }
}

internal sealed class MoveApplicationHandler(RecruitingDbContext db, Visibility visibility, ICurrentUser user, TimeProvider time)
    : ICommandHandler<MoveApplicationCommand, ApplicationDto>
{
    public async Task<ApplicationDto> Handle(MoveApplicationCommand command, CancellationToken ct)
    {
        var application = await visibility.Application(command.Id, RecruitingPermissions.ApplicationMove, ct);
        var target = await db.Stages.AsNoTracking().FirstOrDefaultAsync(s => s.Code == command.Stage && s.IsActive, ct)
            ?? throw new NotFoundException("stage_not_found", "Етап не знайдено.");
        var vacancy = await db.Vacancies.FirstAsync(v => v.Id == application.VacancyId, ct);
        var candidateHasEmail = await db.Candidates.AsNoTracking().AnyAsync(c => c.Id == application.CandidateId && c.Email != null, ct);
        var now = time.GetUtcNow();
        var from = application.StageCode;

        var closesVacancy = false;
        if (application.Status == ApplicationStatus.Active && target.Code == StageCodes.Hired)
        {
            if (!vacancy.IsOpen) throw new AppException("vacancy_closed", "Вакансію закрито: усі місця заповнено.", 409);
            var hired = await db.Applications.CountAsync(a => a.VacancyId == vacancy.Id && a.Status == ApplicationStatus.Hired, ct);
            if (hired >= vacancy.Openings) throw new AppException("vacancy_filled", "Усі місця за вакансією вже заповнено.", 409);
            closesVacancy = hired + 1 >= vacancy.Openings;
        }

        var transition = application.MoveTo(target, from, now, user.UserId, command.Comment, command.SendLetter, command.RejectReason,
            await Context.For(db, vacancy, candidateHasEmail, ct));
        db.Transitions.Add(transition);
        if (closesVacancy) vacancy.Close(now);
        await db.SaveChangesAsync(ct);
        return application.ToDto(now, target.Name);
    }
}

// ---- Карта найму ----

public sealed record GetHiringCardQuery(Guid Id) : IQuery<HiringCardDto>;

internal sealed class GetHiringCardHandler(
    RecruitingDbContext db, Visibility visibility, IAccessDirectory access, TimeProvider time)
    : IQueryHandler<GetHiringCardQuery, HiringCardDto>
{
    public async Task<HiringCardDto> Handle(GetHiringCardQuery query, CancellationToken ct)
    {
        var application = await visibility.Application(query.Id, RecruitingPermissions.CandidateRead, ct);
        var candidate = await db.Candidates.AsNoTracking().FirstAsync(c => c.Id == application.CandidateId, ct);
        var vacancy = await db.Vacancies.AsNoTracking().FirstAsync(v => v.Id == application.VacancyId, ct);
        var requisitionFields = await db.Requisitions.AsNoTracking().Where(r => r.Id == vacancy.RequisitionId)
            .Select(r => r.FieldsJson).FirstOrDefaultAsync(ct) ?? "{}";
        var stages = await db.Stages.AsNoTracking().ToDictionaryAsync(s => s.Code, s => s.Name, ct);
        string StageName(string code) => stages.GetValueOrDefault(code, code);

        var transitions = await db.Transitions.AsNoTracking().Where(t => t.ApplicationId == application.Id).OrderBy(t => t.ChangedAt).ThenBy(t => t.Id).ToListAsync(ct);
        var scorecards = await db.Scorecards.AsNoTracking().Where(s => s.ApplicationId == application.Id).OrderBy(s => s.Id).ToListAsync(ct);
        var comments = await db.Comments.AsNoTracking().Where(c => c.ApplicationId == application.Id).OrderBy(c => c.Id).ToListAsync(ct);
        var decisions = await db.Decisions.AsNoTracking().Where(d => d.ApplicationId == application.Id).OrderBy(d => d.Id).ToListAsync(ct);

        var userIds = transitions.Select(t => t.ChangedBy).Concat(scorecards.Select(s => s.CreatedBy)).Concat(comments.Select(c => c.CreatedBy))
            .Concat(decisions.Select(d => d.CreatedBy)).Append(application.RecruiterId)
            .Where(id => id is not null).Select(id => id!.Value).Distinct().ToList();
        var names = (await access.GetUsers(userIds, ct)).ToDictionary(u => u.UserId, u => u.Name);
        string? Name(Guid? id) => id is { } value ? names.GetValueOrDefault(value) : null;

        var now = time.GetUtcNow();
        var decisionDtos = decisions.Select(d => new DecisionDto(d.Id, d.Decision, d.Comment, d.CreatedBy, Name(d.CreatedBy), d.CreatedAt)).ToList();
        var hired = await db.Applications.CountAsync(a => a.VacancyId == vacancy.Id && a.Status == ApplicationStatus.Hired, ct);

        return new HiringCardDto(
            application.ToDto(now, StageName(application.StageCode)),
            new HiringCardCandidateDto(candidate.Id, candidate.FullName, candidate.Email, candidate.Phones, candidate.City),
            VacancyViews.Summary(vacancy, hired),
            JsonDocument.Parse(requisitionFields).RootElement.Clone(),
            Name(application.RecruiterId),
            transitions.Select(t => new TransitionDto(t.Id, t.FromStage, t.ToStage, StageName(t.ToStage), t.ChangedAt, t.ChangedBy,
                Name(t.ChangedBy), t.Comment, t.LetterSent)).ToList(),
            scorecards.Select(s => new ScorecardDto(s.Id, s.StageCode, s.CreatedBy, Name(s.CreatedBy),
                JsonSerializer.Deserialize<Dictionary<string, int>>(s.ScoresJson) ?? [], s.Recommendation, s.Comment, s.CreatedAt)).ToList(),
            comments.Select(c => new CommentDto(c.Id, c.CreatedBy, Name(c.CreatedBy), c.Text, c.CreatedAt)).ToList(),
            decisionDtos,
            decisionDtos.LastOrDefault());
    }
}

// ---- Перегляд листа ----

public sealed record LetterPreviewQuery(Guid ApplicationId, string Stage) : IQuery<LetterPreviewDto>;

internal sealed class LetterPreviewHandler(RecruitingDbContext db, Visibility visibility, ILetterRenderer renderer)
    : IQueryHandler<LetterPreviewQuery, LetterPreviewDto>
{
    public async Task<LetterPreviewDto> Handle(LetterPreviewQuery query, CancellationToken ct)
    {
        var application = await visibility.Application(query.ApplicationId, RecruitingPermissions.ApplicationMove, ct);
        var stage = await db.Stages.AsNoTracking().FirstOrDefaultAsync(s => s.Code == query.Stage && s.IsActive, ct)
            ?? throw new NotFoundException("stage_not_found", "Етап не знайдено.");
        var candidate = await db.Candidates.AsNoTracking().FirstAsync(c => c.Id == application.CandidateId, ct);
        var hasEmail = candidate.Email is not null;
        if (stage.CandidateTemplate is null) return new LetterPreviewDto(stage.Code, stage.Name, false, hasEmail, null, null);

        var vacancy = await db.Vacancies.AsNoTracking().FirstAsync(v => v.Id == application.VacancyId, ct);
        var letter = await renderer.Render(stage.CandidateTemplate,
            new LetterModel(candidate.FullName, vacancy.Title, vacancy.DepartmentName, stage.Name, null), ct);
        return new LetterPreviewDto(stage.Code, stage.Name, letter is not null, hasEmail, letter?.Subject, letter?.Body);
    }
}

// ---- Оцінки, коментарі, рішення ----

public sealed record AddScorecardCommand(
    Guid ApplicationId, string? Stage, IReadOnlyDictionary<string, int>? Scores, string Recommendation, string? Comment)
    : ICommand<ScorecardDto>;

internal sealed class AddScorecardValidator : AbstractValidator<AddScorecardCommand>
{
    public AddScorecardValidator()
    {
        RuleFor(x => x.Scores).NotNull().Must(s => s is { Count: > 0 and <= 20 }).WithMessage("Вкажіть від 1 до 20 критеріїв.");
        RuleFor(x => x.Scores).Must(s => s is null || s.All(kv => kv.Value is >= 1 and <= 5 && !string.IsNullOrWhiteSpace(kv.Key) && kv.Key.Length <= 100))
            .WithMessage("Оцінка за критерієм — від 1 до 5, назва критерію — до 100 символів.");
        RuleFor(x => x.Recommendation).Must(r => Recommendations.All.Contains(r))
            .WithMessage("Рекомендація: strong_yes, yes, no або strong_no.");
        RuleFor(x => x.Comment).MaximumLength(2000).WithMessage("Коментар не може бути довшим за 2000 символів.");
    }
}

internal sealed class AddScorecardHandler(RecruitingDbContext db, Visibility visibility, ICurrentUser user, TimeProvider time)
    : ICommandHandler<AddScorecardCommand, ScorecardDto>
{
    public async Task<ScorecardDto> Handle(AddScorecardCommand command, CancellationToken ct)
    {
        var application = await visibility.Application(command.ApplicationId, RecruitingPermissions.ScorecardWrite, ct);
        var stage = command.Stage ?? application.StageCode;
        if (!await db.Stages.AnyAsync(s => s.Code == stage, ct)) throw new NotFoundException("stage_not_found", "Етап не знайдено.");

        var scorecard = new Scorecard(application.Id, stage, JsonSerializer.Serialize(command.Scores), command.Recommendation, command.Comment);
        db.Scorecards.Add(scorecard);
        await db.SaveChangesAsync(ct);
        return new ScorecardDto(scorecard.Id, stage, user.UserId, user.Name, command.Scores!, scorecard.Recommendation, scorecard.Comment, time.GetUtcNow());
    }
}

public sealed record AddCommentCommand(Guid ApplicationId, string Text) : ICommand<CommentDto>;

internal sealed class AddCommentValidator : AbstractValidator<AddCommentCommand>
{
    public AddCommentValidator() =>
        RuleFor(x => x.Text).NotEmpty().WithMessage("Введіть текст коментаря.")
            .MaximumLength(4000).WithMessage("Коментар не може бути довшим за 4000 символів.");
}

internal sealed class AddCommentHandler(RecruitingDbContext db, Visibility visibility, ICurrentUser user, TimeProvider time)
    : ICommandHandler<AddCommentCommand, CommentDto>
{
    public async Task<CommentDto> Handle(AddCommentCommand command, CancellationToken ct)
    {
        var application = await visibility.Application(command.ApplicationId, RecruitingPermissions.ScorecardWrite, ct);
        var comment = new ApplicationComment(application.Id, command.Text);
        db.Comments.Add(comment);
        await db.SaveChangesAsync(ct);
        return new CommentDto(comment.Id, user.UserId, user.Name, comment.Text, time.GetUtcNow());
    }
}

public sealed record DecideCommand(Guid ApplicationId, string Decision, string? Comment) : ICommand<DecisionDto>;

internal sealed class DecideValidator : AbstractValidator<DecideCommand>
{
    public DecideValidator()
    {
        RuleFor(x => x.Decision).Must(d => d is DecisionKind.Approve or DecisionKind.Reject).WithMessage("Рішення: approve або reject.");
        RuleFor(x => x.Comment).MaximumLength(2000).WithMessage("Коментар не може бути довшим за 2000 символів.");
        RuleFor(x => x.Comment).NotEmpty().When(x => x.Decision == DecisionKind.Reject).WithMessage("Вкажіть причину відмови.");
    }
}

internal sealed class DecideHandler(RecruitingDbContext db, Visibility visibility, ICurrentUser user, TimeProvider time)
    : ICommandHandler<DecideCommand, DecisionDto>
{
    public async Task<DecisionDto> Handle(DecideCommand command, CancellationToken ct)
    {
        var application = await visibility.Application(command.ApplicationId, RecruitingPermissions.DecisionWrite, ct);
        if (application.Status != ApplicationStatus.Active)
            throw new AppException("application_not_active", "Заявка вже закрита: рішення не приймається.", 409);
        var decision = new ManagerDecision(application.Id, command.Decision, command.Comment);
        db.Decisions.Add(decision);
        await db.SaveChangesAsync(ct);
        return new DecisionDto(decision.Id, decision.Decision, decision.Comment, user.UserId, user.Name, time.GetUtcNow());
    }
}
