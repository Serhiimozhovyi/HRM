using System.Text.Json;
using System.Text.Json.Nodes;
using FluentValidation;
using Hrm.Modules.AiTasks.Contracts;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Modules.Recruiting.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Recruiting.Application.Ai;

public sealed record QuestionSetDto(
    Guid VacancyId, Guid? ApplicationId, IReadOnlyList<QuestionItem> Questions, IReadOnlyList<CriterionItem> Criteria,
    string Source, Guid? AiTaskId, string? Model, DateTimeOffset UpdatedAt);

/// <summary>Пропозиція AI поруч із набором: рекрутер переносить потрібні пункти й зберігає набір (PUT з aiTaskId).</summary>
public sealed record InterviewQuestionsDto(QuestionSetDto? Set, AiTaskStateDto Task, InterviewQuestionsResult? Suggestion);

public sealed record QuestionDecisionItem(string Kind, string Key, string Decision);

internal static class QuestionScope
{
    /// <summary>Предмет питань: вакансія або заявка цієї вакансії; чуже — 404. Повертає тип і id предмета задачі.</summary>
    public static async Task<(Vacancy Vacancy, JobApplication? Application)> Resolve(
        Visibility visibility, Guid vacancyId, Guid? applicationId, string permission, CancellationToken ct)
    {
        var vacancy = await visibility.Vacancy(vacancyId, permission, ct);
        if (applicationId is null) return (vacancy, null);
        var application = await visibility.Application(applicationId.Value, permission, ct);
        if (application.VacancyId != vacancy.Id) throw new NotFoundException("application_not_found", "Заявку кандидата не знайдено.");
        return (vacancy, application);
    }

    public static (string Type, Guid Id) Subject(Vacancy vacancy, JobApplication? application) =>
        application is null ? (RecruitingAiTypes.SubjectVacancy, vacancy.Id) : (RecruitingAiTypes.SubjectApplication, application.Id);
}

// ---- Запуск ----

public sealed record StartInterviewQuestionsCommand(Guid VacancyId, Guid? ApplicationId) : ICommand<AiTaskStartedDto>;

internal sealed class StartInterviewQuestionsHandler(RecruitingDbContext db, Visibility visibility, IAiTaskQueue queue, ICurrentUser user)
    : ICommandHandler<StartInterviewQuestionsCommand, AiTaskStartedDto>
{
    public async Task<AiTaskStartedDto> Handle(StartInterviewQuestionsCommand command, CancellationToken ct)
    {
        var (vacancy, application) = await QuestionScope.Resolve(visibility, command.VacancyId, command.ApplicationId, RecruitingPermissions.AiRequest, ct);
        if (application is not null)
        {
            if (application.Status != ApplicationStatus.Active)
                throw new AppException("application_not_active", "Заявка вже закрита.", 409);
            if (!await db.CandidateProfiles.AnyAsync(p => p.CandidateId == application.CandidateId, ct))
                throw new AppException("no_profile", "Профіль кандидата порожній: спершу розберіть резюме або заповніть профіль.", 422);
        }
        var (subjectType, subjectId) = QuestionScope.Subject(vacancy, application);
        var input = new JsonObject { ["vacancyId"] = vacancy.Id };
        if (application is not null) input["applicationId"] = application.Id;
        var handle = await queue.Enqueue(new EnqueueAiTask(
            RecruitingAiTypes.InterviewQuestions, subjectType, subjectId, vacancy.DepartmentId, input,
            $"{RecruitingAiTypes.InterviewQuestions}:{subjectType}:{subjectId}", user.UserId!.Value), ct);
        return new AiTaskStartedDto(handle.TaskId, handle.Status, handle.Created);
    }
}

// ---- Перегляд ----

public sealed record GetInterviewQuestionsQuery(Guid VacancyId, Guid? ApplicationId) : IQuery<InterviewQuestionsDto>;

internal sealed class GetInterviewQuestionsHandler(RecruitingDbContext db, Visibility visibility, IAiTaskResults results)
    : IQueryHandler<GetInterviewQuestionsQuery, InterviewQuestionsDto>
{
    public async Task<InterviewQuestionsDto> Handle(GetInterviewQuestionsQuery query, CancellationToken ct)
    {
        var (vacancy, application) = await QuestionScope.Resolve(visibility, query.VacancyId, query.ApplicationId, RecruitingPermissions.CandidateRead, ct);
        var set = await db.QuestionSets.AsNoTracking().FirstOrDefaultAsync(s => s.VacancyId == vacancy.Id && s.ApplicationId == query.ApplicationId, ct);
        var (subjectType, subjectId) = QuestionScope.Subject(vacancy, application);
        var view = await results.Latest(RecruitingAiTypes.InterviewQuestions, subjectType, subjectId, ct);
        var suggestion = view is { Status: AiTaskStatuses.Completed, Result: { } r } ? r.Deserialize<InterviewQuestionsResult>(AiJson.Web) : null;
        return new InterviewQuestionsDto(set is null ? null : Map(set), AiTaskStates.From(view), suggestion);
    }

    public static QuestionSetDto Map(InterviewQuestionSet s) => new(
        s.VacancyId, s.ApplicationId, AiJson.Deserialize<List<QuestionItem>>(s.QuestionsJson), AiJson.Deserialize<List<CriterionItem>>(s.CriteriaJson),
        s.Source, s.AiTaskId, s.Model, s.UpdatedAt ?? s.CreatedAt);
}

// ---- Збереження набору ----

public sealed record PutInterviewQuestionsCommand(
    Guid VacancyId, Guid? ApplicationId, IReadOnlyList<QuestionItem> Questions, IReadOnlyList<CriterionItem> Criteria,
    Guid? AiTaskId, IReadOnlyList<QuestionDecisionItem>? Decisions) : ICommand<QuestionSetDto>;

internal sealed class PutInterviewQuestionsValidator : AbstractValidator<PutInterviewQuestionsCommand>
{
    public PutInterviewQuestionsValidator()
    {
        RuleFor(x => x.Questions).NotNull().Must(q => q.Count <= 30).WithMessage("Не більше 30 питань.");
        RuleForEach(x => x.Questions).Must(q => !string.IsNullOrWhiteSpace(q.Question) && !string.IsNullOrWhiteSpace(q.Competency)
                && QuestionTypes.All.Contains(q.Type) && AiResultSchema.Validate(q).Count == 0)
            .WithMessage("Питання: вкажіть компетенцію й текст, тип behavioral/technical/situational, довжини в межах схеми.");
        RuleFor(x => x.Criteria).NotNull().Must(c => c.Count <= 15).WithMessage("Не більше 15 критеріїв.");
        RuleForEach(x => x.Criteria).Must(c => CriterionKeys.IsValid(c.Key) && !string.IsNullOrWhiteSpace(c.Name) && AiResultSchema.Validate(c).Count == 0)
            .WithMessage("Критерій: ключ (латиниця, цифри, «_», «-»), назва й опис у межах довжин.");
        RuleFor(x => x.Criteria).Must(c => c.Select(i => i.Key).Distinct(StringComparer.Ordinal).Count() == c.Count).WithMessage("Ключі критеріїв мають бути унікальні.");
        RuleForEach(x => x.Decisions).Must(d => d is not null && d.Kind is SuggestionKinds.Question or SuggestionKinds.Criterion && SuggestionDecisions.All.Contains(d.Decision))
            .WithMessage("Рішення: kind question або criterion, decision accepted, edited або rejected.");
        RuleFor(x => x.Decisions).Must(d => d is null || d.Where(i => i is not null).Select(i => i.Kind + ":" + i.Key).Distinct(StringComparer.Ordinal).Count() == d.Count)
            .WithMessage("Кожен пункт пропозиції — одне рішення.");
    }
}

internal sealed class PutInterviewQuestionsHandler(RecruitingDbContext db, Visibility visibility, IAiTaskResults results)
    : ICommandHandler<PutInterviewQuestionsCommand, QuestionSetDto>
{
    public Task<QuestionSetDto> Handle(PutInterviewQuestionsCommand command, CancellationToken ct) => Concurrency.Retry(db, async () =>
    {
        var (vacancy, application) = await QuestionScope.Resolve(visibility, command.VacancyId, command.ApplicationId, RecruitingPermissions.InterviewQuestionsWrite, ct);
        var set = await db.QuestionSets.FirstOrDefaultAsync(s => s.VacancyId == vacancy.Id && s.ApplicationId == command.ApplicationId, ct);
        if (set is null) db.QuestionSets.Add(set = new InterviewQuestionSet(vacancy.Id, command.ApplicationId));

        var source = set.Source is QuestionSetSources.Ai or QuestionSetSources.AiEdited ? QuestionSetSources.AiEdited : QuestionSetSources.Manual;
        string? model = source == QuestionSetSources.Manual ? null : set.Model;
        Guid? aiTaskId = source == QuestionSetSources.Manual ? null : set.AiTaskId;

        if (command.AiTaskId is { } taskId)
        {
            var (subjectType, subjectId) = QuestionScope.Subject(vacancy, application);
            var view = await AiTaskStates.Load(results, taskId, RecruitingAiTypes.InterviewQuestions, subjectType, subjectId, ct);
            var suggestion = AiTaskStates.Result<InterviewQuestionsResult>(view);
            var decisions = Decide(suggestion, command);
            var existing = await db.AiDecisions.Where(d => d.AiTaskId == view.Id).ToDictionaryAsync(d => d.ItemKind + ":" + d.ItemKey, ct);
            foreach (var (kind, key, decision) in decisions)
            {
                if (existing.TryGetValue(kind + ":" + key, out var row)) row.Change(decision);
                else db.AiDecisions.Add(new AiSuggestionDecision(view.Id, kind, key, decision));
            }
            source = decisions.All(d => d.Decision == SuggestionDecisions.Accepted)
                && command.Questions.Count == suggestion.Questions.Count && command.Criteria.Count == suggestion.Criteria.Count
                ? QuestionSetSources.Ai : QuestionSetSources.AiEdited;
            model = view.Model;
            aiTaskId = view.Id;
        }

        set.Replace(AiJson.Serialize(command.Questions), AiJson.Serialize(command.Criteria), source, aiTaskId, model);
        await db.SaveChangesAsync(ct);
        return GetInterviewQuestionsHandler.Map(set);
    });

    /// <summary>
    /// Рішення по пунктах пропозиції (q1…, ключі критеріїв): явні з запиту, інші — за збігом із збереженим набором
    /// (точний збіг — accepted, та сама компетенція/ключ з іншим змістом — edited, немає — rejected).
    /// </summary>
    private static List<(string Kind, string Key, string Decision)> Decide(InterviewQuestionsResult suggestion, PutInterviewQuestionsCommand command)
    {
        var explicitDecisions = (command.Decisions ?? []).ToDictionary(d => d.Kind + ":" + d.Key, d => d.Decision);
        var result = new List<(string, string, string)>();
        for (var i = 0; i < suggestion.Questions.Count; i++)
        {
            var q = suggestion.Questions[i];
            var key = $"q{i + 1}";
            var auto = command.Questions.Any(s => s == q) ? SuggestionDecisions.Accepted
                : command.Questions.Any(s => s.Competency == q.Competency) ? SuggestionDecisions.Edited : SuggestionDecisions.Rejected;
            result.Add((SuggestionKinds.Question, key, explicitDecisions.GetValueOrDefault(SuggestionKinds.Question + ":" + key, auto)));
        }
        foreach (var c in suggestion.Criteria)
        {
            var auto = command.Criteria.Any(s => s == c) ? SuggestionDecisions.Accepted
                : command.Criteria.Any(s => s.Key == c.Key) ? SuggestionDecisions.Edited : SuggestionDecisions.Rejected;
            result.Add((SuggestionKinds.Criterion, c.Key, explicitDecisions.GetValueOrDefault(SuggestionKinds.Criterion + ":" + c.Key, auto)));
        }
        return result;
    }
}
