using System.Text.Json.Nodes;
using FluentValidation;
using Hrm.Modules.AiTasks.Contracts;
using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Modules.Recruiting.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Recruiting.Application.Ai;

public sealed record ShortlistRankDto(
    Guid ApplicationId, Guid CandidateId, string CandidateName, string Stage, int Score, string Fit,
    IReadOnlyList<string> Strengths, IReadOnlyList<string> Gaps, string Explanation, string? Decision, bool Shortlisted);

public sealed record ShortlistDto(AiTaskStateDto Task, IReadOnlyList<string> Criteria, IReadOnlyList<ShortlistRankDto> Ranking);

public sealed record ShortlistMarkDto(Guid ApplicationId, bool Shortlisted, string? Source, DateTimeOffset? At);

// ---- Запуск ----

public sealed record StartShortlistCommand(Guid VacancyId, IReadOnlyList<string>? Stages) : ICommand<AiTaskStartedDto>;

internal sealed class StartShortlistHandler(
    RecruitingDbContext db, Visibility visibility, IAiTaskQueue queue, ISettings settings, ICurrentUser user)
    : ICommandHandler<StartShortlistCommand, AiTaskStartedDto>
{
    public async Task<AiTaskStartedDto> Handle(StartShortlistCommand command, CancellationToken ct)
    {
        var vacancy = await visibility.Vacancy(command.VacancyId, RecruitingPermissions.AiRequest, ct);
        if (!vacancy.IsOpen) throw new AppException("vacancy_closed", "Вакансію закрито.", 409);

        var stages = await db.Stages.AsNoTracking().Where(s => s.IsActive && !s.IsTerminal).Select(s => s.Code).ToListAsync(ct);
        var wanted = command.Stages is { Count: > 0 } ? command.Stages.Distinct().ToList() : stages;
        if (wanted.Any(s => !stages.Contains(s)))
            throw new ValidationException([new FluentValidation.Results.ValidationFailure(nameof(command.Stages), "Невідомий або завершальний етап воронки.")]);

        var max = await settings.Get(AiSettingKeys.ShortlistMaxCandidates, AiSettingKeys.DefaultShortlistMaxCandidates, ct);
        // Лише активні заявки з профілем: заявки без профілю не входять (мінімізація ПД: без імен і сирого резюме).
        var ids = await (from a in db.Applications.AsNoTracking()
                         where a.VacancyId == vacancy.Id && a.Status == ApplicationStatus.Active && wanted.Contains(a.StageCode)
                            && db.CandidateProfiles.Any(p => p.CandidateId == a.CandidateId)
                         orderby a.StageEnteredAt, a.Id
                         select a.Id).Take(max).ToListAsync(ct);
        if (ids.Count == 0)
            throw new AppException("no_profiles", "Немає заявок із профілем кандидата: спершу розберіть резюме або заповніть профіль.", 422);

        // Псевдоніми в випадковому порядку: c01 не повинен означати «найдовше на етапі» чи інший впізнаваний порядок.
        var shuffled = ids.ToArray();
        System.Security.Cryptography.RandomNumberGenerator.Shuffle(shuffled.AsSpan());
        var aliases = new JsonObject();
        for (var i = 0; i < shuffled.Length; i++) aliases[$"c{i + 1:00}"] = shuffled[i];
        var handle = await queue.Enqueue(new EnqueueAiTask(
            RecruitingAiTypes.Shortlist, RecruitingAiTypes.SubjectVacancy, vacancy.Id, vacancy.DepartmentId,
            new JsonObject { ["vacancyId"] = vacancy.Id, ["stages"] = new JsonArray(wanted.Select(s => (JsonNode)s!).ToArray()), ["aliases"] = aliases },
            $"{RecruitingAiTypes.Shortlist}:{vacancy.Id}", user.UserId!.Value), ct);
        return new AiTaskStartedDto(handle.TaskId, handle.Status, handle.Created);
    }
}

// ---- Перегляд ----

public sealed record GetShortlistQuery(Guid VacancyId) : IQuery<ShortlistDto>;

internal sealed class GetShortlistHandler(RecruitingDbContext db, Visibility visibility, IAiTaskResults results, IAccessLog accessLog)
    : IQueryHandler<GetShortlistQuery, ShortlistDto>
{
    public async Task<ShortlistDto> Handle(GetShortlistQuery query, CancellationToken ct)
    {
        var vacancy = await visibility.Vacancy(query.VacancyId, RecruitingPermissions.CandidateRead, ct);
        var view = await results.Latest(RecruitingAiTypes.Shortlist, RecruitingAiTypes.SubjectVacancy, vacancy.Id, ct);
        if (view is null) return new ShortlistDto(AiTaskStates.From(null), [], []);
        if (view.Status != AiTaskStatuses.Completed || view.Result is null || view.InputRef is null)
            return new ShortlistDto(AiTaskStates.From(view), [], []);

        var result = AiTaskStates.Result<ShortlistResult>(view);
        var aliases = ShortlistTaskType.Aliases(view.InputRef.Value);
        var applicationIds = aliases.Values.ToList();
        // Псевдонім → заявка; лише ті, що ще активні (рішення за закритою заявкою не потрібне).
        var rows = await (from a in db.Applications.AsNoTracking()
                          join c in db.Candidates.AsNoTracking() on a.CandidateId equals c.Id
                          where applicationIds.Contains(a.Id) && a.VacancyId == vacancy.Id && a.Status == ApplicationStatus.Active
                          select new { Application = a, c.FullName }).ToListAsync(ct);
        var decisions = await db.AiDecisions.AsNoTracking()
            .Where(d => d.AiTaskId == view.Id && d.ItemKind == SuggestionKinds.CandidateRank).ToDictionaryAsync(d => d.ItemKey, d => d.Decision, ct);

        var ranking = new List<ShortlistRankDto>();
        foreach (var item in result.Ranking.OrderByDescending(r => r.Score))
        {
            if (!aliases.TryGetValue(item.Alias, out var applicationId)) continue;
            var row = rows.FirstOrDefault(r => r.Application.Id == applicationId);
            if (row is null) continue;
            ranking.Add(new ShortlistRankDto(applicationId, row.Application.CandidateId, row.FullName, row.Application.StageCode, item.Score, item.Fit,
                item.Strengths, item.Gaps, item.Explanation, decisions.GetValueOrDefault(applicationId.ToString()), row.Application.IsShortlisted));
        }
        if (ranking.Count > 0) await accessLog.RecordMany("candidate", ranking.Select(r => r.CandidateId).ToList(), AccessActions.View, ct);
        return new ShortlistDto(AiTaskStates.From(view), result.Criteria, ranking);
    }
}

// ---- Рішення рекрутера ----

public sealed record ShortlistDecisionItem(Guid ApplicationId, string Decision);

public sealed record DecideShortlistCommand(Guid VacancyId, Guid TaskId, IReadOnlyList<ShortlistDecisionItem> Items) : ICommand<ShortlistDto>;

internal sealed class DecideShortlistValidator : AbstractValidator<DecideShortlistCommand>
{
    public DecideShortlistValidator()
    {
        RuleFor(x => x.Items).NotEmpty().WithMessage("Оберіть хоча б одного кандидата.");
        RuleForEach(x => x.Items).Must(i => i.Decision is SuggestionDecisions.Accepted or SuggestionDecisions.Rejected)
            .WithMessage("Рішення: accepted (до short list) або rejected (не погоджуюсь).");
        RuleFor(x => x.Items).Must(i => i.Select(x => x.ApplicationId).Distinct().Count() == i.Count).WithMessage("Одна заявка — одне рішення.");
    }
}

/// <summary>
/// Accepted ставить позначку short list (джерело ai, бал), rejected лише фіксує незгоду. Жодного шляху до відхилення кандидата чи
/// переміщення між етапами тут немає: це пропозиція, рішення за людиною.
/// </summary>
internal sealed class DecideShortlistHandler(
    RecruitingDbContext db, Visibility visibility, IAiTaskResults results, ICurrentUser user, TimeProvider time, IDispatcher dispatcher)
    : ICommandHandler<DecideShortlistCommand, ShortlistDto>
{
    public async Task<ShortlistDto> Handle(DecideShortlistCommand command, CancellationToken ct)
    {
        await Concurrency.Retry(db, async () =>
        {
            var vacancy = await visibility.Vacancy(command.VacancyId, RecruitingPermissions.ShortlistWrite, ct);
            var view = await AiTaskStates.Load(results, command.TaskId, RecruitingAiTypes.Shortlist, RecruitingAiTypes.SubjectVacancy, vacancy.Id, ct);
            var result = AiTaskStates.Result<ShortlistResult>(view);
            var aliases = ShortlistTaskType.Aliases(view.InputRef!.Value);
            var byApplication = aliases.ToDictionary(a => a.Value, a => a.Key);
            var now = time.GetUtcNow();

            var ids = command.Items.Select(i => i.ApplicationId).ToList();
            var applications = await db.Applications.Where(a => ids.Contains(a.Id) && a.VacancyId == vacancy.Id).ToDictionaryAsync(a => a.Id, ct);
            var existing = await db.AiDecisions.Where(d => d.AiTaskId == view.Id && d.ItemKind == SuggestionKinds.CandidateRank).ToDictionaryAsync(d => d.ItemKey, ct);
            foreach (var item in command.Items)
            {
                if (!byApplication.TryGetValue(item.ApplicationId, out var alias) || !applications.TryGetValue(item.ApplicationId, out var application))
                    throw new NotFoundException("application_not_found", "Заявку кандидата не знайдено.");
                var rank = result.Ranking.First(r => r.Alias == alias);

                if (item.Decision == SuggestionDecisions.Accepted)
                    application.Shortlist(now, user.UserId, ShortlistSources.Ai, rank.Score, view.Id);
                else if (application.ShortlistSource == ShortlistSources.Ai && application.AiTaskId == view.Id)
                    application.RemoveFromShortlist();

                var key = item.ApplicationId.ToString();
                if (existing.TryGetValue(key, out var previous)) previous.Change(item.Decision);
                else db.AiDecisions.Add(new AiSuggestionDecision(view.Id, SuggestionKinds.CandidateRank, key, item.Decision));
            }
            await db.SaveChangesAsync(ct);
            return 0;
        });
        return await dispatcher.Query(new GetShortlistQuery(command.VacancyId), ct);
    }
}

public static class ShortlistSources
{
    public const string Manual = "manual";
    public const string Ai = "ai";
}

// ---- Ручна позначка ----

public sealed record SetShortlistCommand(Guid ApplicationId, bool Shortlisted) : ICommand<ShortlistMarkDto>;

internal sealed class SetShortlistHandler(RecruitingDbContext db, Visibility visibility, ICurrentUser user, TimeProvider time)
    : ICommandHandler<SetShortlistCommand, ShortlistMarkDto>
{
    public Task<ShortlistMarkDto> Handle(SetShortlistCommand command, CancellationToken ct) => Concurrency.Retry(db, async () =>
    {
        var application = await visibility.Application(command.ApplicationId, RecruitingPermissions.ShortlistWrite, ct);
        if (command.Shortlisted) application.Shortlist(time.GetUtcNow(), user.UserId, ShortlistSources.Manual, null, null);
        else application.RemoveFromShortlist();
        await db.SaveChangesAsync(ct);
        return new ShortlistMarkDto(application.Id, application.IsShortlisted, application.ShortlistSource, application.ShortlistedAt);
    });
}
