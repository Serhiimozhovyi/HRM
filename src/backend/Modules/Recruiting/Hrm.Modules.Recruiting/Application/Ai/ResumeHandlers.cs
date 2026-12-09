using System.Text.Json;
using FluentValidation;
using FluentValidation.Results;
using Hrm.Modules.AiTasks.Contracts;
using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.Files.Contracts;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Modules.Recruiting.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;
using System.Text.Json.Nodes;
using Npgsql;

namespace Hrm.Modules.Recruiting.Application.Ai;

public sealed record AiTaskStartedDto(Guid TaskId, string Status, bool Created);

public sealed record ItemDecisionDto(string Key, string Decision, JsonElement? Value = null);

public sealed record DecisionRecordDto(string Kind, string Key, string Decision, Guid? ById, DateTimeOffset At);

/// <summary>Статус AI-задачі для екрана: код помилки замість тексту агента (текст може містити фрагменти резюме).</summary>
public sealed record AiTaskStateDto(Guid? TaskId, string? Status, string? ErrorCode, DateTimeOffset? FinishedAt, string? Model);

internal static class AiTaskStates
{
    public static AiTaskStateDto From(AiTaskView? view) =>
        view is null ? new AiTaskStateDto(null, null, null, null, null) : new(view.Id, view.Status, view.ErrorCode, view.FinishedAt, view.Model);

    public static async Task<AiTaskView> Load(IAiTaskResults results, Guid taskId, string type, string subjectType, Guid subjectId, CancellationToken ct)
    {
        var view = await results.Get(taskId, ct);
        if (view is null || view.Type != type || view.SubjectType != subjectType || view.SubjectId != subjectId)
            throw new NotFoundException("ai_task_not_found", "AI-задачу не знайдено.");
        return view;
    }

    public static T Result<T>(AiTaskView view) where T : class
    {
        if (view.Status != AiTaskStatuses.Completed || view.Result is not { } result)
            throw new AppException("ai_task_not_completed", "AI-задача ще не завершена або результат стерто.", 409);
        return result.Deserialize<T>(AiJson.Web)
            ?? throw new AppException("ai_task_not_completed", "AI-задача ще не завершена або результат стерто.", 409);
    }
}

// ---- Запуск ----

public sealed record StartResumeParseCommand(Guid CandidateId, Guid FileId) : ICommand<AiTaskStartedDto>;

internal sealed class StartResumeParseHandler(
    RecruitingDbContext db, Visibility visibility, IFileStore files, IAiTaskQueue queue, ICurrentUser user)
    : ICommandHandler<StartResumeParseCommand, AiTaskStartedDto>
{
    public async Task<AiTaskStartedDto> Handle(StartResumeParseCommand command, CancellationToken ct)
    {
        var candidate = await visibility.Candidate(command.CandidateId, RecruitingPermissions.AiRequest, ct);
        if (candidate.MergedIntoId is not null)
            throw new AppException("candidate_already_merged", "Кандидата об'єднано з іншим записом.", 409);
        if (!await db.CandidateFiles.AsNoTracking().AnyAsync(f => f.CandidateId == candidate.Id && f.FileId == command.FileId && f.Kind == CandidateFileKind.Resume, ct))
            throw new NotFoundException("file_not_found", "Файл резюме цього кандидата не знайдено.");
        var stored = (await files.Describe([command.FileId], ct)).FirstOrDefault()
            ?? throw new NotFoundException("file_not_found", "Файл резюме цього кандидата не знайдено.");
        if (stored.ScanStatus is not (FileScanStatus.Clean or FileScanStatus.Skipped))
            throw new AppException("file_not_scanned", "Файл ще не пройшов антивірусну перевірку або заражений.", 409);

        var handle = await queue.Enqueue(new EnqueueAiTask(
            RecruitingAiTypes.ResumeParse, RecruitingAiTypes.SubjectCandidate, candidate.Id, null,
            new JsonObject { ["candidateId"] = candidate.Id, ["fileId"] = command.FileId },
            $"{RecruitingAiTypes.ResumeParse}:{candidate.Id}:{command.FileId}", user.UserId!.Value), ct);
        return new AiTaskStartedDto(handle.TaskId, handle.Status, handle.Created);
    }
}

// ---- Перегляд пропозиції ----

public sealed record ProfileDto(
    Guid CandidateId, bool Exists, string? Summary, decimal? TotalExperienceYears, IReadOnlyList<string> Skills,
    IReadOnlyList<LanguageItem> Languages, IReadOnlyList<ExperienceItem> Experience, IReadOnlyList<EducationItem> Education,
    string? Source, Guid? AiTaskId, string? Model, DateTimeOffset? UpdatedAt);

public sealed record ResumeCurrentDto(string FullName, string? Email, IReadOnlyList<string> Phones, string? City, ProfileDto Profile);

public sealed record ResumeParseDto(
    AiTaskStateDto Task, ResumeCurrentDto Current, ResumeParseResult? Suggestion, IReadOnlyList<DecisionRecordDto> Decisions);

internal static class ProfileViews
{
    public static ProfileDto Empty(Guid candidateId) =>
        new(candidateId, false, null, null, [], [], [], [], null, null, null, null);

    public static ProfileDto Map(Guid candidateId, CandidateProfile? p) => p is null ? Empty(candidateId) : new(
        candidateId, true, p.Summary, p.TotalExperienceYears, p.Skills,
        AiJson.Deserialize<List<LanguageItem>>(p.LanguagesJson), AiJson.Deserialize<List<ExperienceItem>>(p.ExperienceJson),
        AiJson.Deserialize<List<EducationItem>>(p.EducationJson), p.Source, p.AiTaskId, p.Model, p.UpdatedAt ?? p.CreatedAt);
}

public sealed record GetResumeParseQuery(Guid CandidateId, Guid TaskId) : IQuery<ResumeParseDto>;

internal sealed class GetResumeParseHandler(RecruitingDbContext db, Visibility visibility, IAiTaskResults results, IAccessLog accessLog)
    : IQueryHandler<GetResumeParseQuery, ResumeParseDto>
{
    public async Task<ResumeParseDto> Handle(GetResumeParseQuery query, CancellationToken ct)
    {
        var candidate = await visibility.Candidate(query.CandidateId, RecruitingPermissions.CandidateRead, ct);
        var view = await AiTaskStates.Load(results, query.TaskId, RecruitingAiTypes.ResumeParse, RecruitingAiTypes.SubjectCandidate, candidate.Id, ct);
        var profile = await db.CandidateProfiles.AsNoTracking().FirstOrDefaultAsync(p => p.CandidateId == candidate.Id, ct);
        var decisions = await db.AiDecisions.AsNoTracking().Where(d => d.AiTaskId == view.Id).OrderBy(d => d.CreatedAt).ToListAsync(ct);
        await accessLog.Record("candidate", candidate.Id, AccessActions.View, ct);
        return new ResumeParseDto(
            AiTaskStates.From(view),
            new ResumeCurrentDto(candidate.FullName, candidate.Email, candidate.Phones, candidate.City, ProfileViews.Map(candidate.Id, profile)),
            view.Status == AiTaskStatuses.Completed && view.Result is { } r ? r.Deserialize<ResumeParseResult>(AiJson.Web) : null,
            decisions.Select(d => new DecisionRecordDto(d.ItemKind, d.ItemKey, d.Decision, d.CreatedBy, d.CreatedAt)).ToList());
    }
}

// ---- Прийняття ----

public sealed record ApplyResumeParseCommand(Guid CandidateId, Guid TaskId, IReadOnlyList<ItemDecisionDto> Fields, IReadOnlyList<ItemDecisionDto> Profile)
    : ICommand<CandidateDto>;

internal sealed class ApplyResumeParseValidator : AbstractValidator<ApplyResumeParseCommand>
{
    public ApplyResumeParseValidator()
    {
        RuleForEach(x => x.Fields).Must(f => ResumeFields.Contact.Contains(f.Key)).WithMessage("Невідоме поле контактів.");
        RuleForEach(x => x.Profile).Must(f => ResumeFields.Profile.Contains(f.Key)).WithMessage("Невідоме поле профілю.");
        RuleForEach(x => x.Fields).Must(f => SuggestionDecisions.All.Contains(f.Decision)).WithMessage("Рішення: accepted, edited або rejected.");
        RuleForEach(x => x.Profile).Must(f => SuggestionDecisions.All.Contains(f.Decision)).WithMessage("Рішення: accepted, edited або rejected.");
        RuleForEach(x => x.Fields).Must(f => f.Decision != SuggestionDecisions.Edited || f.Value is not null).WithMessage("Для «edited» вкажіть значення.");
        RuleForEach(x => x.Profile).Must(f => f.Decision != SuggestionDecisions.Edited || f.Value is not null).WithMessage("Для «edited» вкажіть значення.");
        RuleFor(x => x).Must(x => x.Fields.Concat(x.Profile).Any()).OverridePropertyName("fields").WithMessage("Оберіть хоча б одне рішення.");
        RuleFor(x => x).Must(x => x.Fields.Select(f => f.Key).Distinct().Count() == x.Fields.Count
                && x.Profile.Select(f => f.Key).Distinct().Count() == x.Profile.Count)
            .OverridePropertyName("fields").WithMessage("Кожне поле — одне рішення.");
    }
}

internal sealed class ApplyResumeParseHandler(
    RecruitingDbContext db, Visibility visibility, IAiTaskResults results, CandidateViews views)
    : ICommandHandler<ApplyResumeParseCommand, CandidateDto>
{
    public Task<CandidateDto> Handle(ApplyResumeParseCommand command, CancellationToken ct) =>
        Concurrency.Retry(db, () => Run(command, ct));

    private async Task<CandidateDto> Run(ApplyResumeParseCommand command, CancellationToken ct)
    {
        var candidate = await visibility.Candidate(command.CandidateId, RecruitingPermissions.CandidateWrite, ct);
        if (candidate.MergedIntoId is not null)
            throw new AppException("candidate_already_merged", "Кандидата об'єднано з іншим записом.", 409);
        var view = await AiTaskStates.Load(results, command.TaskId, RecruitingAiTypes.ResumeParse, RecruitingAiTypes.SubjectCandidate, candidate.Id, ct);
        var suggestion = AiTaskStates.Result<ResumeParseResult>(view);
        if (await db.AiDecisions.AnyAsync(d => d.AiTaskId == view.Id, ct)) throw AlreadyApplied();

        ApplyContacts(candidate, command.Fields, suggestion);
        await CheckDuplicates(candidate, ct);
        await ApplyProfile(candidate, command.Profile, suggestion, view, ct);

        foreach (var d in command.Fields) db.AiDecisions.Add(new AiSuggestionDecision(view.Id, SuggestionKinds.Field, d.Key, d.Decision));
        foreach (var d in command.Profile) db.AiDecisions.Add(new AiSuggestionDecision(view.Id, SuggestionKinds.Profile, d.Key, d.Decision));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "ux_candidate_identity_email_phone" })
        {
            throw Duplicate();
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: DecisionIndex })
        {
            // Паралельне застосування тієї самої пропозиції виграло: рішення вже збережено.
            throw AlreadyApplied();
        }
        return await views.Build(candidate, ct);
    }

    private const string DecisionIndex = "ix_ai_suggestion_decision_ai_task_id_item_kind_item_key";

    private static AppException AlreadyApplied() => new("ai_suggestion_already_applied", "Рішення за цією пропозицією вже збережено.", 409);

    private static AppException Duplicate() => new("candidate_possible_duplicate",
        "Кандидат з такими контактами може вже бути в базі. Додайте його на вакансію за email або телефоном.", 409);

    /// <summary>Значення «edited» від користувача: неправильний тип JSON (рядок замість списку тощо) — 400, а не 500.</summary>
    private static T? Value<T>(ItemDecisionDto d, T? suggested)
    {
        if (d.Decision != SuggestionDecisions.Edited) return suggested;
        try
        {
            return d.Value!.Value.Deserialize<T>(AiJson.Edited);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NotSupportedException)
        {
            throw Invalid(d.Key, "Значення не відповідає типу поля.");
        }
    }

    private bool _contactsChanged, _nameChanged, _emailChanged, _phonesChanged;

    private void ApplyContacts(Candidate candidate, IReadOnlyList<ItemDecisionDto> decisions, ResumeParseResult suggestion)
    {
        string? fullName = null, city = null, email = candidate.Email;
        IReadOnlyList<string>? phones = null;
        var setEmail = false;
        foreach (var d in decisions.Where(d => d.Decision != SuggestionDecisions.Rejected))
        {
            switch (d.Key)
            {
                case ResumeFields.FullName:
                    fullName = Value(d, suggestion.FullName);
                    if (string.IsNullOrWhiteSpace(fullName)) throw Invalid(d.Key, "Вкажіть ПІБ.");
                    if (fullName.Length > 300) throw Invalid(d.Key, "ПІБ не може бути довшим за 300 символів.");
                    _nameChanged = true;
                    break;
                case ResumeFields.Email:
                    var raw = Value(d, suggestion.Emails.FirstOrDefault());
                    email = string.IsNullOrWhiteSpace(raw) ? null : CandidateNormalizer.Email(raw) ?? throw Invalid(d.Key, "Некоректна адреса електронної пошти.");
                    setEmail = _emailChanged = true;
                    break;
                case ResumeFields.Phones:
                    var list = Value(d, suggestion.Phones) ?? [];
                    if (list.Count > 5) throw Invalid(d.Key, "Не більше п'яти телефонів.");
                    if (list.Any(p => p is null)) throw Invalid(d.Key, "Некоректний номер телефону.");
                    phones = list.Select(p => CandidateNormalizer.Phone(p) ?? throw Invalid(d.Key, "Некоректний номер телефону.")).Distinct().ToList();
                    _phonesChanged = true;
                    break;
                case ResumeFields.City:
                    city = Value(d, suggestion.City) ?? "";
                    if (city.Length > 100) throw Invalid(d.Key, "Місто не може бути довшим за 100 символів.");
                    break;
            }
        }
        var contactsAfter = (setEmail ? email : candidate.Email, phones ?? candidate.Phones);
        if (string.IsNullOrWhiteSpace(contactsAfter.Item1) && contactsAfter.Item2.Count == 0)
            throw Invalid("contacts", "Вкажіть email або телефон кандидата.");
        _contactsChanged = fullName is not null || setEmail || phones is not null || city is not null;
        if (_contactsChanged) candidate.ApplyContacts(fullName, setEmail, email, phones, city);
    }

    private static ValidationException Invalid(string key, string message) => new([new ValidationFailure(key, message)]);

    /// <summary>Нові контакти проходять ту саму перевірку дублікатів, що й ручне введення (409 candidate_possible_duplicate).</summary>
    private async Task CheckDuplicates(Candidate candidate, CancellationToken ct)
    {
        if (!_emailChanged && !_phonesChanged && !_nameChanged) return;
        Concurrency.Touch(db, candidate);

        var identities = await db.CandidateIdentities.Where(i => i.CandidateId == candidate.Id).ToListAsync(ct);
        if (_nameChanged) db.CandidateIdentities.RemoveRange(identities.Where(i => i.Kind == IdentityKind.Name));
        if (_emailChanged) db.CandidateIdentities.RemoveRange(identities.Where(i => i.Kind == IdentityKind.Email));
        if (_phonesChanged) db.CandidateIdentities.RemoveRange(identities.Where(i => i.Kind == IdentityKind.Phone));

        var fresh = CandidateIdentity.For(candidate.Id, candidate.FullName, candidate.Email, candidate.Phones)
            .Where(i => (i.Kind == IdentityKind.Name && _nameChanged) || (i.Kind == IdentityKind.Email && _emailChanged)
                || (i.Kind == IdentityKind.Phone && _phonesChanged)).ToList();
        var exact = fresh.Where(i => i.Kind != IdentityKind.Name).Select(i => i.Value).ToList();
        if (exact.Count > 0 && await db.CandidateIdentities.AnyAsync(
                i => i.CandidateId != candidate.Id && i.Kind != IdentityKind.Name && exact.Contains(i.Value), ct))
            throw Duplicate();
        db.CandidateIdentities.AddRange(fresh);
    }

    private async Task ApplyProfile(
        Candidate candidate, IReadOnlyList<ItemDecisionDto> decisions, ResumeParseResult suggestion, AiTaskView view, CancellationToken ct)
    {
        var applied = decisions.Where(d => d.Decision != SuggestionDecisions.Rejected).ToList();
        if (applied.Count == 0) return;
        var profile = await db.CandidateProfiles.FirstOrDefaultAsync(p => p.CandidateId == candidate.Id, ct);
        var isNew = profile is null;
        if (profile is null) db.CandidateProfiles.Add(profile = new CandidateProfile(candidate.Id));

        foreach (var d in applied)
        {
            switch (d.Key)
            {
                case ResumeFields.Summary:
                    var summary = Value(d, suggestion.Summary);
                    if (summary is { Length: > 4000 }) throw Invalid(d.Key, "Резюме — до 4000 символів.");
                    profile.SetSummary(summary);
                    break;
                case ResumeFields.TotalExperienceYears:
                    var years = Value<decimal?>(d, suggestion.TotalExperienceYears is { } y ? (decimal)y : null);
                    if (years is < 0 or > 80) throw Invalid(d.Key, "Досвід — від 0 до 80 років.");
                    profile.SetYears(years);
                    break;
                case ResumeFields.Skills:
                    var skills = Value(d, suggestion.Skills) ?? [];
                    if (skills.Count > 60 || skills.Any(s => s is null || s.Length > 80)) throw Invalid(d.Key, "Навички: до 60 пунктів, кожен до 80 символів.");
                    profile.SetSkills(skills.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()));
                    break;
                case ResumeFields.Languages:
                    profile.SetLanguages(AiJson.Serialize(CheckList(Value(d, suggestion.Languages), 10, d.Key)));
                    break;
                case ResumeFields.Experience:
                    profile.SetExperience(AiJson.Serialize(CheckList(Value(d, suggestion.Experience), 30, d.Key)));
                    break;
                case ResumeFields.Education:
                    profile.SetEducation(AiJson.Serialize(CheckList(Value(d, suggestion.Education), 10, d.Key)));
                    break;
            }
        }
        var edited = applied.Any(d => d.Decision == SuggestionDecisions.Edited);
        var source = !edited && (isNew || profile.Source == ProfileSources.Ai) ? ProfileSources.Ai : ProfileSources.AiEdited;
        profile.MarkSource(source, view.Id, view.Model);
    }

    private static List<T> CheckList<T>(List<T>? items, int max, string key)
    {
        var list = items ?? [];
        if (list.Count > max) throw Invalid(key, $"Не більше {max} пунктів.");
        var errors = AiResultSchema.Validate(list);
        if (errors.Count > 0) throw Invalid(key, errors[0]);
        return list;
    }
}

// ---- Ручний профіль (заглушка ADR-0011) ----

public sealed record GetProfileQuery(Guid CandidateId) : IQuery<ProfileDto>;

internal sealed class GetProfileHandler(RecruitingDbContext db, Visibility visibility, IAccessLog accessLog) : IQueryHandler<GetProfileQuery, ProfileDto>
{
    public async Task<ProfileDto> Handle(GetProfileQuery query, CancellationToken ct)
    {
        var candidate = await visibility.Candidate(query.CandidateId, RecruitingPermissions.CandidateRead, ct);
        var profile = await db.CandidateProfiles.AsNoTracking().FirstOrDefaultAsync(p => p.CandidateId == candidate.Id, ct);
        if (profile is not null) await accessLog.Record("candidate", candidate.Id, AccessActions.View, ct);
        return ProfileViews.Map(candidate.Id, profile);
    }
}

public sealed record PutProfileCommand(
    Guid CandidateId, string? Summary, decimal? TotalExperienceYears, IReadOnlyList<string>? Skills, IReadOnlyList<LanguageItem>? Languages,
    IReadOnlyList<ExperienceItem>? Experience, IReadOnlyList<EducationItem>? Education) : ICommand<ProfileDto>;

internal sealed class PutProfileValidator : AbstractValidator<PutProfileCommand>
{
    public PutProfileValidator()
    {
        RuleFor(x => x.Summary).MaximumLength(4000).WithMessage("Резюме — до 4000 символів.");
        RuleFor(x => x.TotalExperienceYears).InclusiveBetween(0, 80).When(x => x.TotalExperienceYears is not null).WithMessage("Досвід — від 0 до 80 років.");
        RuleFor(x => x.Skills).Must(s => s is null || (s.Count <= 60 && s.All(i => !string.IsNullOrWhiteSpace(i) && i.Length <= 80)))
            .WithMessage("Навички: до 60 пунктів, кожен до 80 символів.");
        RuleFor(x => x.Languages).Must(l => l is null || (l.Count <= 10 && AiResultSchema.Validate(l.ToList()).Count == 0)).WithMessage("Мови: до 10 пунктів, назва й рівень — до 50 символів.");
        RuleFor(x => x.Experience).Must(l => l is null || (l.Count <= 30 && AiResultSchema.Validate(l.ToList()).Count == 0)).WithMessage("Досвід: до 30 місць, поля в межах довжин.");
        RuleFor(x => x.Education).Must(l => l is null || (l.Count <= 10 && AiResultSchema.Validate(l.ToList()).Count == 0)).WithMessage("Освіта: до 10 пунктів, поля в межах довжин.");
    }
}

internal sealed class PutProfileHandler(RecruitingDbContext db, Visibility visibility) : ICommandHandler<PutProfileCommand, ProfileDto>
{
    public Task<ProfileDto> Handle(PutProfileCommand command, CancellationToken ct) => Concurrency.Retry(db, async () =>
    {
        var candidate = await visibility.Candidate(command.CandidateId, RecruitingPermissions.CandidateWrite, ct);
        if (candidate.MergedIntoId is not null)
            throw new AppException("candidate_already_merged", "Кандидата об'єднано з іншим записом: заповніть профіль основного.", 409);
        var profile = await db.CandidateProfiles.FirstOrDefaultAsync(p => p.CandidateId == candidate.Id, ct);
        var previous = profile?.Source;
        if (profile is null) db.CandidateProfiles.Add(profile = new CandidateProfile(candidate.Id));
        // Ручна правка профілю з AI лишає позначку, що початок був від AI.
        var source = previous is ProfileSources.Ai or ProfileSources.AiEdited ? ProfileSources.AiEdited : ProfileSources.Manual;
        profile.Replace(command.Summary, command.TotalExperienceYears, (command.Skills ?? []).Select(s => s.Trim()),
            AiJson.Serialize(command.Languages ?? []), AiJson.Serialize(command.Experience ?? []), AiJson.Serialize(command.Education ?? []),
            source, source == ProfileSources.Manual ? null : profile.AiTaskId, source == ProfileSources.Manual ? null : profile.Model);
        await db.SaveChangesAsync(ct);
        return ProfileViews.Map(candidate.Id, profile);
    });
}
