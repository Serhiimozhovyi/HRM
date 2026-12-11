using System.Text.Json;
using FluentValidation;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Notifications.Contracts;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Modules.Recruiting.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Recruiting.Application;

// ---- Заявка кандидата на вакансію ----

public sealed record ApplyCandidateCommand(Guid VacancyId, Guid CandidateId, bool SendLetter) : ICommand<ApplicationDto>;

internal sealed class ApplyCandidateHandler(
    RecruitingDbContext db, Visibility visibility, ApplicationStarter starter) : ICommandHandler<ApplyCandidateCommand, ApplicationDto>
{
    public Task<ApplicationDto> Handle(ApplyCandidateCommand command, CancellationToken ct) =>
        Concurrency.Retry(db, async () =>
        {
            var vacancy = await visibility.Vacancy(command.VacancyId, RecruitingPermissions.CandidateWrite, ct);
            var candidate = await visibility.Candidate(command.CandidateId, RecruitingPermissions.CandidateWrite, ct);
            return await starter.Start(vacancy, candidate, command.SendLetter, ct);
        });
}

/// <summary>
/// Додає наявного кандидата на вакансію за точним збігом нормалізованого email або телефону, у будь-якій області видимості:
/// заявка в підрозділі користувача робить кандидата видимим йому. Так HRM не розкриває, що кандидат є в чужій області.
/// </summary>
public sealed record ApplyByContactCommand(Guid VacancyId, string? Email, string? Phone, bool SendLetter) : ICommand<ApplicationDto>;

internal sealed class ApplyByContactValidator : AbstractValidator<ApplyByContactCommand>
{
    public ApplyByContactValidator()
    {
        RuleFor(x => x).Must(x => !string.IsNullOrWhiteSpace(x.Email) || !string.IsNullOrWhiteSpace(x.Phone))
            .OverridePropertyName("contacts").WithMessage("Вкажіть email або телефон кандидата.");
        RuleFor(x => x.Email).Must(e => string.IsNullOrWhiteSpace(e) || CandidateNormalizer.Email(e) is not null)
            .WithMessage("Некоректна адреса електронної пошти.");
        RuleFor(x => x.Phone).Must(p => string.IsNullOrWhiteSpace(p) || CandidateNormalizer.Phone(p) is not null)
            .WithMessage("Некоректний номер телефону.");
    }
}

internal sealed class ApplyByContactHandler(
    RecruitingDbContext db, Visibility visibility, ApplicationStarter starter) : ICommandHandler<ApplyByContactCommand, ApplicationDto>
{
    public Task<ApplicationDto> Handle(ApplyByContactCommand command, CancellationToken ct) =>
        Concurrency.Retry(db, async () =>
        {
            var vacancy = await visibility.Vacancy(command.VacancyId, RecruitingPermissions.CandidateWrite, ct);
            var email = CandidateNormalizer.Email(command.Email);
            var phone = CandidateNormalizer.Phone(command.Phone);

            Guid? candidateId = null;
            if (email is not null)
                candidateId = await db.CandidateIdentities.AsNoTracking().Where(i => i.Kind == IdentityKind.Email && i.Value == email)
                    .Select(i => (Guid?)i.CandidateId).FirstOrDefaultAsync(ct);
            if (candidateId is null && phone is not null)
                candidateId = await db.CandidateIdentities.AsNoTracking().Where(i => i.Kind == IdentityKind.Phone && i.Value == phone)
                    .Select(i => (Guid?)i.CandidateId).FirstOrDefaultAsync(ct);
            if (candidateId is null) throw new NotFoundException("candidate_not_found", "Кандидата з такими контактами не знайдено.");

            var candidate = await db.Candidates.FirstAsync(c => c.Id == candidateId, ct);
            return await starter.Start(vacancy, candidate, command.SendLetter, ct);
        });
}

/// <summary>Спільна частина «кандидат на вакансію»: перевірки, перший етап, історія, лист (з урахуванням тоглу).</summary>
internal sealed class ApplicationStarter(RecruitingDbContext db, IFeatureToggles toggles, ICurrentUser user, TimeProvider time)
{
    public async Task<ApplicationDto> Start(Vacancy vacancy, Candidate candidate, bool sendLetter, CancellationToken ct, Guid? bulkOperationId = null)
    {
        if (!vacancy.IsOpen) throw new AppException("vacancy_closed", "Вакансію закрито: додати кандидата неможливо.", 409);
        if (candidate.MergedIntoId is not null)
            throw new AppException("candidate_already_merged", "Кандидата об'єднано з іншим записом: оберіть основний запис.", 409);
        if (await db.Applications.AnyAsync(a => a.CandidateId == candidate.Id && a.VacancyId == vacancy.Id, ct))
            throw new AppException("application_exists", "Кандидат уже доданий на цю вакансію.", 409);

        // Рядок кандидата «торкаємося»: паралельне злиття змінює його xmin, і одна зі сторін отримає конфлікт, а не заявку до об'єднаного запису.
        Concurrency.Touch(db, candidate);

        var first = await db.Stages.AsNoTracking().Where(s => s.IsActive && !s.IsTerminal).OrderBy(s => s.SortOrder).FirstAsync(ct);
        var now = time.GetUtcNow();
        var toggleOn = await toggles.IsEnabled(RecruitingModule.LettersFeature.Key, ct);
        var letters = sendLetter && toggleOn;
        var application = JobApplication.Start(candidate.Id, vacancy, user.UserId);
        application.SetBulkOperation(bulkOperationId);
        var transition = application.MoveTo(first, null, now, user.UserId, null, letters, null,
            await Context.For(db, vacancy, candidate.Email is not null, ct));
        transition.SetBulkOperation(bulkOperationId);
        db.Applications.Add(application);
        db.Transitions.Add(transition);
        await db.SaveChangesAsync(ct);
        return application.ToDto(now, first.Name, db.VersionOf(application), first.SlaDays, transition.Id,
            LetterStatuses.Of(sendLetter, toggleOn, first.CandidateTemplate, candidate.Email is not null));
    }
}

internal static class Concurrency
{
    private const int Attempts = 3;

    /// <summary>
    /// Виконує дію знову, якщо рядок змінили паралельно (xmin): контекст очищається, дані читаються заново.
    /// Після останньої спроби — 409 concurrent_update.
    /// </summary>
    public static async Task<T> Retry<T>(RecruitingDbContext db, Func<Task<T>> action)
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

    /// <summary>Примушує UPDATE рядка (UpdatedAt) із перевіркою xmin, навіть якщо полів не змінено.</summary>
    public static void Touch(DbContext db, Entity entity) =>
        db.Entry(entity).Property(nameof(Entity.UpdatedAt)).IsModified = true;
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

/// <param name="Version">Версія найму (<c>xmin</c>), яку бачить клієнт; застаріла — 409 <c>application_version_conflict</c>. Без неї — як раніше.</param>
public sealed record MoveApplicationCommand(Guid Id, string Stage, string? Comment, bool SendLetter, string? RejectReason, uint? Version = null)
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

internal sealed record MoveOutcome(JobApplication Application, PipelineStage Target, StageTransition Transition, LetterStatusDto Letter);

/// <summary>
/// Перехід найму на етап: спільна логіка одиничної (<see cref="MoveApplicationHandler"/>) і масової (<see cref="BulkRunner"/>) дії.
/// Зберігає зміну (історія, події й лист в outbox) однією транзакцією. Перевірки видимості й версії робить викликач.
/// </summary>
internal sealed class ApplicationMover(RecruitingDbContext db, IFeatureToggles toggles, ICurrentUser user, TimeProvider time)
{
    public const string VacancyClosedReason = "Вакансію закрито";

    public async Task<MoveOutcome> Move(
        JobApplication application, PipelineStage target, string? comment, bool sendLetter, string? rejectReason, Guid? bulkOperationId, CancellationToken ct)
    {
        var vacancy = await db.Vacancies.FirstAsync(v => v.Id == application.VacancyId, ct);
        var candidateHasEmail = await db.Candidates.AsNoTracking().AnyAsync(c => c.Id == application.CandidateId && c.Email != null, ct);
        var now = time.GetUtcNow();
        var from = application.StageCode;
        var active = application.Status == ApplicationStatus.Active;

        // Переміщення можливі лише на відкритій вакансії.
        if (active && !vacancy.IsOpen)
            throw new AppException("vacancy_closed", "Вакансію закрито: кандидата не можна переміщувати.", 409);

        // Лист ставимо в чергу лише коли тогл recruiting.letters увімкнено: історія відображає фактичний стан.
        var toggleOn = await toggles.IsEnabled(RecruitingModule.LettersFeature.Key, ct);
        var letters = sendLetter && toggleOn;

        var closesVacancy = false;
        if (active && target.Code == StageCodes.Hired)
            closesVacancy = vacancy.RegisterHire(now);

        var transition = application.MoveTo(target, from, now, user.UserId, comment, letters, rejectReason,
            await Context.For(db, vacancy, candidateHasEmail, ct));
        application.SetBulkOperation(bulkOperationId);
        transition.SetBulkOperation(bulkOperationId);
        db.Transitions.Add(transition);

        if (closesVacancy)
        {
            // Решта активних заявок знімається тією ж транзакцією: без листів і сповіщень.
            var others = await db.Applications.Where(a => a.VacancyId == vacancy.Id && a.Status == ApplicationStatus.Active && a.Id != application.Id)
                .ToListAsync(ct);
            var withdrawContext = await Context.For(db, vacancy, false, ct);
            foreach (var other in others)
            {
                var withdrawn = other.Withdraw(now, user.UserId, VacancyClosedReason, withdrawContext);
                other.SetBulkOperation(bulkOperationId);
                withdrawn.SetBulkOperation(bulkOperationId);
                db.Transitions.Add(withdrawn);
            }
        }
        await db.SaveChangesAsync(ct);
        return new MoveOutcome(application, target, transition, LetterStatuses.Of(sendLetter, toggleOn, target.CandidateTemplate, candidateHasEmail));
    }
}

internal sealed class MoveApplicationHandler(
    RecruitingDbContext db, Visibility visibility, ApplicationMover mover, IAccessDirectory access, TimeProvider time)
    : ICommandHandler<MoveApplicationCommand, ApplicationDto>
{
    public const string VacancyClosedReason = ApplicationMover.VacancyClosedReason;

    public async Task<ApplicationDto> Handle(MoveApplicationCommand command, CancellationToken ct)
    {
        // З версією клієнта повтор не потрібен: конфлікт означає, що користувач дивиться на застарілий стан (TDD, «Етап найму»).
        if (command.Version is not null)
        {
            try { return await Run(command, ct); }
            catch (DbUpdateConcurrencyException)
            {
                var conflict = await Conflict(command.Id, ct);
                // Версія найму та сама: збійшов інший рядок (вакансія при наймі), а не застарілий вигляд користувача.
                if (conflict.Extensions!["version"] is uint current && current == command.Version)
                    throw new AppException("concurrent_update", "Дані змінено паралельно. Оновіть сторінку й повторіть дію.", 409);
                throw conflict;
            }
        }
        return await Concurrency.Retry(db, () => Run(command, ct));
    }

    private async Task<ApplicationDto> Run(MoveApplicationCommand command, CancellationToken ct)
    {
        var application = await visibility.Application(command.Id, RecruitingPermissions.ApplicationMove, ct);
        var target = await db.Stages.AsNoTracking().FirstOrDefaultAsync(s => s.Code == command.Stage && s.IsActive, ct)
            ?? throw new NotFoundException("stage_not_found", "Етап не знайдено.");
        if (command.Version is { } version)
        {
            // Права вже перевірено (чужий найм дав 404), тож поточний стан розкривається лише тому, хто його бачить.
            if (db.VersionOf(application) != version) throw await Conflict(application, ct);
            db.Entry(application).Property<uint>("xmin").OriginalValue = version;
        }
        var outcome = await mover.Move(application, target, command.Comment, command.SendLetter, command.RejectReason, null, ct);
        var stage = outcome.Target;
        return application.ToDto(time.GetUtcNow(), stage.Name, db.VersionOf(application), stage.SlaDays, outcome.Transition.Id, outcome.Letter);
    }

    private async Task<AppException> Conflict(Guid id, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var application = await db.Applications.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct)
            ?? throw new NotFoundException("application_not_found", "Заявку кандидата не знайдено.");
        return await Conflict(application, ct);
    }

    /// <summary>409 з фактичним станом найму й тим, хто змінив його востаннє: інтерфейс повертає картку на сервер-етап і каже, чия це зміна.</summary>
    private async Task<AppException> Conflict(JobApplication application, CancellationToken ct)
    {
        var version = db.Entry(application).State == EntityState.Detached
            ? await db.Applications.AsNoTracking().Where(a => a.Id == application.Id).Select(a => EF.Property<uint>(a, "xmin")).FirstAsync(ct)
            : db.VersionOf(application);
        var stageName = await db.Stages.AsNoTracking().Where(s => s.Code == application.StageCode).Select(s => s.Name).FirstOrDefaultAsync(ct);
        var by = application.UpdatedBy;
        var name = by is { } id ? (await access.GetUsers([id], ct)).FirstOrDefault()?.Name : null;
        return new AppException("application_version_conflict", "Найм уже змінили: оновіть картку й повторіть дію.", 409, new Dictionary<string, object?>
        {
            ["currentStage"] = application.StageCode,
            ["currentStageName"] = stageName,
            ["currentStatus"] = application.Status.ToString().ToLowerInvariant(),
            ["version"] = version,
            ["changedById"] = by,
            ["changedByName"] = name,
            ["changedAt"] = application.UpdatedAt ?? application.StageEnteredAt
        });
    }
}

// ---- Карта найму ----

public sealed record GetHiringCardQuery(Guid Id) : IQuery<HiringCardDto>;

internal sealed class GetHiringCardHandler(
    RecruitingDbContext db, Visibility visibility, IAccessDirectory access, TimeProvider time,
    IEnumerable<IQuestionnaireStatusSource> questionnaires)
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
        async Task<int?> StageSla(string code, CancellationToken token) =>
            await db.Stages.AsNoTracking().Where(st => st.Code == code).Select(st => st.SlaDays).FirstOrDefaultAsync(token);
        string StageName(string code) => code == StageCodes.Withdrawn ? "Знято: вакансію закрито" : stages.GetValueOrDefault(code, code);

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
        var security = await db.SecurityChecks.AsNoTracking().Where(c => c.ApplicationId == application.Id)
            .OrderByDescending(c => c.CreatedAt).ThenByDescending(c => c.Id).FirstOrDefaultAsync(ct);
        QuestionnaireStatusInfo? questionnaire = null;
        foreach (var source in questionnaires)
            if ((questionnaire = await source.Get(application.Id, ct)) is not null) break;

        return new HiringCardDto(
            application.ToDto(now, StageName(application.StageCode), db.VersionOf(application), await StageSla(application.StageCode, ct)),
            new HiringCardCandidateDto(candidate.Id, candidate.FullName, candidate.Email, candidate.Phones, candidate.City),
            VacancyViews.Summary(vacancy, hired),
            RequisitionFields.PublicOnly(requisitionFields),
            Name(application.RecruiterId),
            transitions.Select(t => new TransitionDto(t.Id, t.FromStage, t.ToStage, StageName(t.ToStage), t.ChangedAt, t.ChangedBy,
                Name(t.ChangedBy), t.Comment, t.LetterSent)).ToList(),
            scorecards.Select(s => new ScorecardDto(s.Id, s.StageCode, s.CreatedBy, Name(s.CreatedBy),
                JsonSerializer.Deserialize<Dictionary<string, int>>(s.ScoresJson) ?? [], s.Recommendation, s.Comment, s.CreatedAt)).ToList(),
            comments.Select(c => new CommentDto(c.Id, c.CreatedBy, Name(c.CreatedBy), c.Text, c.CreatedAt)).ToList(),
            decisionDtos,
            decisionDtos.LastOrDefault(),
            security is null ? null : new SecurityConclusionDto(security.Conclusion, security.CreatedAt),
            questionnaire);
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

// ---- Висновок служби безпеки (БВ-21) ----

public sealed record RecordSecurityCheckCommand(Guid ApplicationId, string Conclusion, string? Comment) : ICommand<SecurityCheckDto>;

internal sealed class RecordSecurityCheckValidator : AbstractValidator<RecordSecurityCheckCommand>
{
    public RecordSecurityCheckValidator()
    {
        RuleFor(x => x.Conclusion).Must(c => SecurityConclusions.All.Contains(c))
            .WithMessage("Висновок: recommended, not_recommended або conditional.");
        RuleFor(x => x.Comment).MaximumLength(2000).WithMessage("Коментар не може бути довшим за 2000 символів.");
        RuleFor(x => x.Comment).NotEmpty().When(x => x.Conclusion != SecurityConclusions.Recommended)
            .WithMessage("Для висновку «не рекомендовано» або «умовно» вкажіть коментар.");
    }
}

internal sealed class RecordSecurityCheckHandler(RecruitingDbContext db, Visibility visibility, ICurrentUser user, TimeProvider time)
    : ICommandHandler<RecordSecurityCheckCommand, SecurityCheckDto>
{
    public async Task<SecurityCheckDto> Handle(RecordSecurityCheckCommand command, CancellationToken ct)
    {
        var application = await visibility.Application(command.ApplicationId, RecruitingPermissions.SecurityCheckWrite, ct);
        var record = new SecurityCheck(application.Id, command.Conclusion, command.Comment);
        db.SecurityChecks.Add(record);
        await db.SaveChangesAsync(ct);
        return new SecurityCheckDto(record.Id, record.Conclusion, record.Comment, user.UserId, user.Name, time.GetUtcNow());
    }
}

public sealed record ListSecurityChecksQuery(Guid ApplicationId) : IQuery<IReadOnlyList<SecurityCheckDto>>;

internal sealed class ListSecurityChecksHandler(RecruitingDbContext db, Visibility visibility, IAccessDirectory access)
    : IQueryHandler<ListSecurityChecksQuery, IReadOnlyList<SecurityCheckDto>>
{
    public async Task<IReadOnlyList<SecurityCheckDto>> Handle(ListSecurityChecksQuery query, CancellationToken ct)
    {
        var application = await visibility.Application(query.ApplicationId, RecruitingPermissions.SecurityCheckWrite, ct);
        var rows = await db.SecurityChecks.AsNoTracking().Where(c => c.ApplicationId == application.Id)
            .OrderBy(c => c.CreatedAt).ThenBy(c => c.Id).ToListAsync(ct);
        var names = (await access.GetUsers(rows.Where(r => r.CreatedBy is not null).Select(r => r.CreatedBy!.Value).Distinct().ToList(), ct))
            .ToDictionary(u => u.UserId, u => u.Name);
        return rows.Select(r => new SecurityCheckDto(r.Id, r.Conclusion, r.Comment, r.CreatedBy,
            r.CreatedBy is { } id ? names.GetValueOrDefault(id) : null, r.CreatedAt)).ToList();
    }
}
