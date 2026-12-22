using FluentValidation;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Files.Contracts;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Modules.Recruiting.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.Recruiting.Application;

public static class RecruitingSettings
{
    public const string DuplicateSimilarity = "recruiting.duplicate-similarity";
    public const double DefaultDuplicateSimilarity = 0.6;
    public const string VacancyAgeDays = "recruiting.vacancy-age-days";
    public const string DefaultVacancyAgeDays = "60,90";
}

/// <summary>Збирає картку кандидата: файли (метадані з Files) і заявки в області видимості користувача.</summary>
internal sealed class CandidateViews(RecruitingDbContext db, Visibility visibility, IFileStore files, IDataScope scope, IAccessDirectory access, ICurrentUser user, TimeProvider time)
{
    public async Task<CandidateDto> Build(Candidate c, CancellationToken ct)
    {
        var source = await db.Sources.AsNoTracking().FirstAsync(s => s.Id == c.SourceId, ct);
        var candidateFiles = await db.CandidateFiles.AsNoTracking().Where(f => f.CandidateId == c.Id).OrderBy(f => f.Id).ToListAsync(ct);
        var described = (await files.Describe(candidateFiles.Select(f => f.FileId).ToList(), ct)).ToDictionary(f => f.Id);
        var fileDtos = candidateFiles.Where(f => described.ContainsKey(f.FileId)).Select(f => f.ToDto(described[f.FileId])).ToList();

        var allowed = await scope.DepartmentIds(RecruitingPermissions.CandidateRead, ct);
        var applications = db.Applications.AsNoTracking().Where(a => a.CandidateId == c.Id);
        if (!allowed.Unrestricted)
        {
            var ids = allowed.DepartmentIds.ToList();
            var me = allowed.Own ? user.UserId : null;
            applications = applications.Where(a => ids.Contains(a.DepartmentId) || (me != null && a.CreatedBy == me));
        }
        var rows = await (from a in applications
                          join v in db.Vacancies.AsNoTracking() on a.VacancyId equals v.Id
                          orderby a.Id descending
                          select new { Application = a, v.Title, v.DepartmentName }).ToListAsync(ct);
        var stages = await db.Stages.AsNoTracking().ToDictionaryAsync(s => s.Code, s => s.Name, ct);
        var now = time.GetUtcNow();
        var applicationDtos = rows.Select(r => new CandidateApplicationDto(
            r.Application.Id, r.Application.VacancyId, r.Title, r.DepartmentName, r.Application.StageCode,
            stages.GetValueOrDefault(r.Application.StageCode, r.Application.StageCode), r.Application.Status.ToString().ToLowerInvariant(),
            r.Application.StageEnteredAt, r.Application.SlaDueAt,
            r.Application.Status == ApplicationStatus.Active && SlaCalculator.IsOverdue(r.Application.SlaDueAt, now))).ToList();

        return new CandidateDto(c.Id, c.FullName, c.Email, c.Phones, c.City, source.Code, source.Name, c.ConsentGivenOn,
            c.MergedIntoId, c.CreatedAt, c.CreatedBy, fileDtos, applicationDtos, c.Number,
            await Reserve(c.Id, ct), c.ReserveSince, ReserveRules.Days(c.ReserveSince, now));
    }

    /// <summary>Історія резерву без кількості завершених наймів: серед них можуть бути найми поза областю читача. Причину бачить лише той, хто веде резерв.</summary>
    private async Task<IReadOnlyList<ReserveEventDto>> Reserve(Guid candidateId, CancellationToken ct)
    {
        var entries = await db.ReserveEntries.AsNoTracking().Where(e => e.CandidateId == candidateId)
            .OrderByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id).Take(50).ToListAsync(ct);
        if (entries.Count == 0) return [];
        var names = (await access.GetUsers(entries.Where(e => e.CreatedBy is not null).Select(e => e.CreatedBy!.Value).Distinct().ToList(), ct))
            .ToDictionary(u => u.UserId, u => u.Name);
        // Право й область разом: рекрутер одного підрозділу, який бачить кандидата лише як керівник іншого, резерву не веде.
        var keeper = user.Has(RecruitingPermissions.CandidateWrite)
            && await (await visibility.Candidates(RecruitingPermissions.CandidateWrite, ct)).AnyAsync(c => c.Id == candidateId, ct);
        return entries.Select(e => new ReserveEventDto(e.Action, e.CreatedAt, e.CreatedBy is { } by ? names.GetValueOrDefault(by) : null,
            keeper ? e.Reason : null)).ToList();
    }
}

// ---- Дублікати за контактами ----

internal sealed class CandidateDuplicates(RecruitingDbContext db, Visibility visibility)
{
    /// <summary>Обмеження, яке ловить гонку двох записів з тим самим email чи телефоном.</summary>
    private const string ContactIndex = "ux_candidate_identity_email_phone";

    public static bool IsContactConflict(DbUpdateException ex) =>
        ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation, ConstraintName: ContactIndex };

    /// <summary>
    /// Точні збіги email і телефону (<c>candidate_identity</c>). Видимий збіг — 409 <c>candidate_exists</c> з id наявної картки
    /// (спершу збіг за email, потім за телефоном); лише невидимий — 409 <c>candidate_possible_duplicate</c> без жодних даних;
    /// змішаний випадок — лише про видимого. <paramref name="except"/> — картка, яку саме змінюють: її власні контакти не є збігом.
    /// Схожість ПІБ створення не блокує (її показує matchCandidates до збереження).
    /// </summary>
    public async Task EnsureNoDuplicate(string? email, IReadOnlyList<string> phones, Guid? except, CancellationToken ct)
    {
        var hits = new List<(Guid CandidateId, string Kind)>();
        if (email is not null)
            hits.AddRange((await db.CandidateIdentities.AsNoTracking().Where(i => i.Kind == IdentityKind.Email && i.Value == email)
                .Select(i => i.CandidateId).ToListAsync(ct)).Select(id => (id, IdentityKind.Email)));
        if (phones.Count > 0)
            hits.AddRange((await db.CandidateIdentities.AsNoTracking().Where(i => i.Kind == IdentityKind.Phone && phones.Contains(i.Value))
                .Select(i => i.CandidateId).ToListAsync(ct)).Select(id => (id, IdentityKind.Phone)));
        hits.RemoveAll(h => h.CandidateId == except);
        if (hits.Count == 0) return;

        var ids = hits.Select(h => h.CandidateId).Distinct().ToList();
        var visible = await (await visibility.Candidates(RecruitingPermissions.CandidateRead, ct)).AsNoTracking()
            .Where(c => ids.Contains(c.Id)).Select(c => new { c.Id, c.Number }).ToListAsync(ct);
        if (visible.Count > 0)
        {
            var visibleIds = visible.Select(v => v.Id).ToHashSet();
            var first = hits.First(h => visibleIds.Contains(h.CandidateId));
            var reasons = hits.Where(h => h.CandidateId == first.CandidateId).Select(h => h.Kind).Distinct().Order().ToList();
            throw new AppException("candidate_exists", "Такий кандидат уже є. Відкрийте наявну картку замість створення нової.", 409,
                new Dictionary<string, object?>
                {
                    ["existingCandidateId"] = first.CandidateId,
                    ["existingCandidateNumber"] = visible.First(v => v.Id == first.CandidateId).Number,
                    ["reasons"] = reasons
                });
        }
        // Збіг лише з невидимим: не розкриваємо ні даних, ні області. Додати його на вакансію можна за контактом (by-contact).
        throw new AppException("candidate_possible_duplicate",
            "Кандидат з такими контактами може вже бути в базі. Додайте його на вакансію за email або телефоном.", 409);
    }
}

// ---- Створення ----

public sealed record CreateCandidateCommand(
    string FullName, string? Email, IReadOnlyList<string>? Phones, string? City, string SourceCode, DateOnly ConsentGivenOn)
    : ICommand<CandidateDto>;

internal sealed class CreateCandidateValidator : AbstractValidator<CreateCandidateCommand>
{
    public CreateCandidateValidator()
    {
        RuleFor(x => x.FullName).NotEmpty().WithMessage("Вкажіть ПІБ кандидата.")
            .MaximumLength(300).WithMessage("ПІБ не може бути довшим за 300 символів.");
        RuleFor(x => x.Email).Must(e => string.IsNullOrWhiteSpace(e) || CandidateNormalizer.Email(e) is not null)
            .WithMessage("Некоректна адреса електронної пошти.");
        RuleFor(x => x.Phones).Must(p => p is null || p.Count <= 5).WithMessage("Не більше п'яти телефонів.");
        RuleForEach(x => x.Phones).Must(p => CandidateNormalizer.Phone(p) is not null)
            .WithMessage("Некоректний номер телефону.");
        RuleFor(x => x.City).MaximumLength(100).WithMessage("Місто не може бути довшим за 100 символів.");
        RuleFor(x => x.SourceCode).NotEmpty().WithMessage("Вкажіть джерело кандидата.");
        RuleFor(x => x.ConsentGivenOn).Must(d => d != default).WithMessage("Вкажіть дату згоди кандидата на обробку персональних даних.");
        RuleFor(x => x).Must(x => !string.IsNullOrWhiteSpace(x.Email) || x.Phones is { Count: > 0 })
            .OverridePropertyName("contacts").WithMessage("Вкажіть email або телефон кандидата.");
    }
}

internal sealed class CreateCandidateHandler(RecruitingDbContext db, CandidateDuplicates duplicates, CandidateViews views, TimeProvider time)
    : ICommandHandler<CreateCandidateCommand, CandidateDto>
{
    public async Task<CandidateDto> Handle(CreateCandidateCommand command, CancellationToken ct)
    {
        if (command.ConsentGivenOn > DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime).AddDays(1))
            throw new ValidationException([new FluentValidation.Results.ValidationFailure(nameof(command.ConsentGivenOn), "Дата згоди не може бути в майбутньому.")]);
        var source = await db.Sources.AsNoTracking().FirstOrDefaultAsync(s => s.Code == command.SourceCode && s.IsActive, ct)
            ?? throw new ValidationException([new FluentValidation.Results.ValidationFailure(nameof(command.SourceCode), "Невідоме джерело кандидата.")]);

        var email = CandidateNormalizer.Email(command.Email);
        var phones = (command.Phones ?? []).Select(CandidateNormalizer.Phone).Where(p => p is not null).Select(p => p!).Distinct().ToList();

        // Дві спроби: після гонки (унікальний індекс) кроки 3-4 повторюються, і другий запит отримує ту саму відповідь,
        // що й послідовний: candidate_exists з id першого (автор бачить кандидата, якого щойно створив).
        for (var attempt = 1; ; attempt++)
        {
            await duplicates.EnsureNoDuplicate(email, phones, null, ct);
            var candidate = Candidate.Create(command.FullName, email, phones, command.City, source.Id, command.ConsentGivenOn);
            db.Candidates.Add(candidate);
            db.CandidateIdentities.AddRange(CandidateIdentity.For(candidate.Id, candidate.FullName, email, phones));
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (attempt == 1 && CandidateDuplicates.IsContactConflict(ex))
            {
                db.ChangeTracker.Clear();
                continue;
            }
            // Після коміту відповідь будується без токена запиту: кандидата вже створено, і скасування тут дало б помилку замість 201
            // (ідемпотентний повтор тоді не отримав би збереженої відповіді).
            return await views.Build(candidate, CancellationToken.None);
        }
    }
}

// ---- Зміна контактів ----

public sealed record UpdateCandidateCommand(Guid Id, string FullName, string? Email, IReadOnlyList<string>? Phones, string? City) : ICommand<CandidateDto>;

internal sealed class UpdateCandidateValidator : AbstractValidator<UpdateCandidateCommand>
{
    public UpdateCandidateValidator()
    {
        RuleFor(x => x.FullName).NotEmpty().WithMessage("Вкажіть ПІБ кандидата.")
            .MaximumLength(300).WithMessage("ПІБ не може бути довшим за 300 символів.");
        RuleFor(x => x.Email).Must(e => string.IsNullOrWhiteSpace(e) || CandidateNormalizer.Email(e) is not null)
            .WithMessage("Некоректна адреса електронної пошти.");
        RuleFor(x => x.Phones).Must(p => p is null || p.Count <= 5).WithMessage("Не більше п'яти телефонів.");
        RuleForEach(x => x.Phones).Must(p => CandidateNormalizer.Phone(p) is not null).WithMessage("Некоректний номер телефону.");
        RuleFor(x => x.City).MaximumLength(100).WithMessage("Місто не може бути довшим за 100 символів.");
    }
}

/// <summary>Виправляє ПІБ, контакти й місто. Джерело й дата згоди не змінюються: це факти першого внесення.</summary>
internal sealed class UpdateCandidateHandler(RecruitingDbContext db, Visibility visibility, CandidateDuplicates duplicates, CandidateViews views)
    : ICommandHandler<UpdateCandidateCommand, CandidateDto>
{
    public Task<CandidateDto> Handle(UpdateCandidateCommand command, CancellationToken ct) => Concurrency.Retry(db, () => Run(command, ct));

    private async Task<CandidateDto> Run(UpdateCandidateCommand command, CancellationToken ct)
    {
        var candidate = await visibility.Candidate(command.Id, RecruitingPermissions.CandidateWrite, ct);
        if (candidate.MergedIntoId is not null)
            throw new AppException("candidate_already_merged", "Кандидата об'єднано з іншим записом: змінюйте контакти там.", 409);

        var email = CandidateNormalizer.Email(command.Email);
        var phones = (command.Phones ?? []).Select(CandidateNormalizer.Phone).Where(p => p is not null).Select(p => p!).Distinct().ToList();
        // Картку без контактів (імпорт із сайту) можна правити; прибрати останній контакт — ні.
        if (email is null && phones.Count == 0 && (candidate.Email is not null || candidate.Phones.Count > 0))
            throw new ValidationException([new FluentValidation.Results.ValidationFailure("contacts", "Вкажіть email або телефон кандидата.")]);
        await duplicates.EnsureNoDuplicate(email, phones, candidate.Id, ct);

        // Ключі пошуку змінюємо лише для того, що змінилося: контакти, успадковані від об'єднаних карток, лишаються.
        var before = CandidateIdentity.For(candidate.Id, candidate.FullName, candidate.Email, candidate.Phones).Select(i => (i.Kind, i.Value)).ToHashSet();
        candidate.ApplyContacts(command.FullName, true, email, phones, command.City ?? "");
        Concurrency.Touch(db, candidate);
        var after = CandidateIdentity.For(candidate.Id, candidate.FullName, candidate.Email, candidate.Phones).DistinctBy(i => (i.Kind, i.Value)).ToList();
        var keep = after.Select(i => (i.Kind, i.Value)).ToHashSet();
        var stored = await db.CandidateIdentities.Where(i => i.CandidateId == candidate.Id).ToListAsync(ct);
        db.CandidateIdentities.RemoveRange(stored.Where(i => before.Contains((i.Kind, i.Value)) && !keep.Contains((i.Kind, i.Value))));
        var known = stored.Select(i => (i.Kind, i.Value)).ToHashSet();
        db.CandidateIdentities.AddRange(after.Where(i => !known.Contains((i.Kind, i.Value))));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (CandidateDuplicates.IsContactConflict(ex))
        {
            throw new AppException("candidate_possible_duplicate", "Кандидат з такими контактами може вже бути в базі.", 409);
        }
        return await views.Build(candidate, ct);
    }
}

// ---- Збіги ----

public sealed record MatchCandidatesQuery(string? FullName, string? Email, IReadOnlyList<string>? Phones)
    : IQuery<IReadOnlyList<CandidateMatchDto>>;

internal sealed class MatchCandidatesValidator : AbstractValidator<MatchCandidatesQuery>
{
    public MatchCandidatesValidator() =>
        RuleFor(x => x).Must(x => !string.IsNullOrWhiteSpace(x.FullName) || !string.IsNullOrWhiteSpace(x.Email) || x.Phones is { Count: > 0 })
            .OverridePropertyName("criteria").WithMessage("Вкажіть ПІБ, email або телефон для пошуку збігів.");
}

internal sealed class MatchCandidatesHandler(RecruitingDbContext db, Visibility visibility, ISettings settings)
    : IQueryHandler<MatchCandidatesQuery, IReadOnlyList<CandidateMatchDto>>
{
    public async Task<IReadOnlyList<CandidateMatchDto>> Handle(MatchCandidatesQuery query, CancellationToken ct)
    {
        var reasons = new Dictionary<Guid, HashSet<string>>();
        var similarity = new Dictionary<Guid, double>();
        void Add(Guid id, string reason)
        {
            if (!reasons.TryGetValue(id, out var set)) reasons[id] = set = [];
            set.Add(reason);
        }

        if (CandidateNormalizer.Email(query.Email) is { } email)
            foreach (var id in await db.CandidateIdentities.Where(i => i.Kind == IdentityKind.Email && i.Value == email).Select(i => i.CandidateId).ToListAsync(ct))
                Add(id, "email");

        var phones = (query.Phones ?? []).Select(CandidateNormalizer.Phone).Where(p => p is not null).Select(p => p!).Distinct().ToList();
        if (phones.Count > 0)
            foreach (var id in await db.CandidateIdentities.Where(i => i.Kind == IdentityKind.Phone && phones.Contains(i.Value)).Select(i => i.CandidateId).ToListAsync(ct))
                Add(id, "phone");

        var threshold = await settings.Get(RecruitingSettings.DuplicateSimilarity, RecruitingSettings.DefaultDuplicateSimilarity, ct);
        foreach (var key in CandidateNormalizer.NameKeys(query.FullName))
        {
            // Префільтр оператором % (використовує GIN-індекс) діє з порогом pg_trgm за замовчуванням 0.3.
            var names = db.CandidateIdentities.Where(i => i.Kind == IdentityKind.Name);
            if (threshold >= 0.3) names = names.Where(i => EF.Functions.TrigramsAreSimilar(i.Value, key));
            var hits = await names
                .Select(i => new { i.CandidateId, Similarity = EF.Functions.TrigramsSimilarity(i.Value, key) })
                .Where(x => x.Similarity >= threshold)
                .ToListAsync(ct);
            foreach (var hit in hits)
            {
                Add(hit.CandidateId, "name");
                similarity[hit.CandidateId] = Math.Max(similarity.GetValueOrDefault(hit.CandidateId), hit.Similarity);
            }
        }
        if (reasons.Count == 0) return [];

        var ids = reasons.Keys.ToList();
        var visible = await (await visibility.Candidates(RecruitingPermissions.CandidateWrite, ct))
            .AsNoTracking().Where(c => ids.Contains(c.Id) && c.MergedIntoId == null).ToListAsync(ct);
        return visible
            .Select(c => new CandidateMatchDto(c.Id, c.FullName, c.Email, c.Phones, reasons[c.Id].Order().ToList(),
                Math.Round(similarity.GetValueOrDefault(c.Id), 3)))
            .OrderByDescending(m => m.Reasons.Count(r => r != "name")).ThenByDescending(m => m.NameSimilarity)
            .ToList();
    }
}

// ---- Читання ----

public sealed record GetCandidateQuery(Guid Id) : IQuery<CandidateDto>;

internal sealed class GetCandidateHandler(Visibility visibility, CandidateViews views) : IQueryHandler<GetCandidateQuery, CandidateDto>
{
    public async Task<CandidateDto> Handle(GetCandidateQuery query, CancellationToken ct) =>
        await views.Build(await visibility.Candidate(query.Id, RecruitingPermissions.CandidateRead, ct), ct);
}

public sealed record ListCandidatesQuery(string? Search, string? Cursor, int Limit) : IQuery<Page<CandidateListItemDto>>;

internal sealed class ListCandidatesHandler(RecruitingDbContext db, Visibility visibility)
    : IQueryHandler<ListCandidatesQuery, Page<CandidateListItemDto>>
{
    public async Task<Page<CandidateListItemDto>> Handle(ListCandidatesQuery query, CancellationToken ct)
    {
        var limit = Math.Clamp(query.Limit, 1, 100);
        var q = (await visibility.Candidates(RecruitingPermissions.CandidateRead, ct)).AsNoTracking().Where(c => c.MergedIntoId == null);

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            var name = CandidateNormalizer.Name(term);
            var email = CandidateNormalizer.Email(term);
            var phone = term.Any(char.IsLetter) ? null : CandidateNormalizer.Phone(term);
            var matched = db.CandidateIdentities.Where(i =>
                (name != "" && i.Kind == IdentityKind.Name && i.Value.Contains(name))
                || (email != null && i.Kind == IdentityKind.Email && i.Value == email)
                || (phone != null && i.Kind == IdentityKind.Phone && i.Value == phone)).Select(i => i.CandidateId);
            q = q.Where(c => matched.Contains(c.Id) || EF.Functions.ILike(c.FullName, "%" + term.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%"));
        }
        if (query.Cursor is not null && Guid.TryParse(query.Cursor, out var after)) q = q.Where(c => c.Id.CompareTo(after) < 0);

        var rows = await q.OrderByDescending(c => c.Id).Take(limit + 1).ToListAsync(ct);
        var sources = await db.Sources.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Code, ct);
        var items = rows.Take(limit)
            .Select(c => new CandidateListItemDto(c.Id, c.FullName, c.Email, c.Phones, c.City, sources.GetValueOrDefault(c.SourceId, ""), c.CreatedAt))
            .ToList();
        return new Page<CandidateListItemDto>(items, rows.Count > limit ? items[^1].Id.ToString() : null);
    }
}

// ---- Злиття ----

public sealed record MergeCandidatesCommand(Guid TargetId, Guid SourceId) : ICommand<CandidateDto>;

internal sealed class MergeCandidatesHandler(
    RecruitingDbContext db, Visibility visibility, CandidateViews views, IDataScope scope, IFileStore files,
    ILogger<MergeCandidatesHandler> logger)
    : ICommandHandler<MergeCandidatesCommand, CandidateDto>
{
    public async Task<CandidateDto> Handle(MergeCandidatesCommand command, CancellationToken ct)
    {
        if (command.TargetId == command.SourceId)
            throw new AppException("merge_same_candidate", "Не можна об'єднати кандидата із самим собою.", 400);
        var (target, movedFiles) = await Concurrency.Retry(db, () => Merge(command, ct));

        // Файли Files живуть в окремому контексті: owner оновлюємо після коміту. Якщо це не вдалося, політика доступу
        // однаково знаходить власника за прив'язкою candidate_file, тож файл лишається доступним.
        try
        {
            await files.Reassign(movedFiles, new FileOwner(RecruitingFileOwner.Module, RecruitingFileOwner.Candidate, target.Id), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Не вдалося оновити власника файлів після злиття в {CandidateId}", target.Id);
        }
        return await views.Build(target, ct);
    }

    private async Task<(Candidate Target, List<Guid> Files)> Merge(MergeCandidatesCommand command, CancellationToken ct)
    {
        var target = await visibility.Candidate(command.TargetId, RecruitingPermissions.CandidateMerge, ct);
        var source = await visibility.Candidate(command.SourceId, RecruitingPermissions.CandidateMerge, ct);
        await EnsureMergeScopeCoversBoth(target, source, ct);
        if (target.MergedIntoId is not null)
            throw new AppException("candidate_already_merged", "Кандидата вже об'єднано з іншим записом.", 409);

        var sourceApplications = await db.Applications.Where(a => a.CandidateId == source.Id).ToListAsync(ct);
        var targetVacancies = await db.Applications.Where(a => a.CandidateId == target.Id).Select(a => a.VacancyId).ToListAsync(ct);
        if (sourceApplications.Any(a => targetVacancies.Contains(a.VacancyId)))
            throw new AppException("merge_same_vacancy", "Обидва кандидати мають заявку на одну вакансію: об'єднання неможливе.", 409);

        // Обидва рядки оновлюються завжди: паралельна заявка чи інше злиття змінить xmin, і одна зі сторін повторить дію.
        Concurrency.Touch(db, target);
        target.AbsorbDuplicate(source);
        foreach (var application in sourceApplications) application.ReassignTo(target.Id);

        var sourceFiles = await db.CandidateFiles.Where(f => f.CandidateId == source.Id).ToListAsync(ct);
        foreach (var file in sourceFiles) file.ReassignTo(target.Id);
        foreach (var entry in await db.ReserveEntries.Where(e => e.CandidateId == source.Id).ToListAsync(ct)) entry.ReassignTo(target.Id);

        // Профіль: переходить до основного кандидата, а якщо в нього вже є свій, профіль джерела видаляється (запис в аудит).
        var sourceProfile = await db.CandidateProfiles.FirstOrDefaultAsync(p => p.CandidateId == source.Id, ct);
        if (sourceProfile is not null)
        {
            if (await db.CandidateProfiles.AnyAsync(p => p.CandidateId == target.Id, ct)) db.CandidateProfiles.Remove(sourceProfile);
            else sourceProfile.ReassignTo(target.Id);
        }

        var targetNames = (await db.CandidateIdentities.Where(i => i.CandidateId == target.Id && i.Kind == IdentityKind.Name)
            .Select(i => i.Value).ToListAsync(ct)).ToHashSet();
        foreach (var identity in await db.CandidateIdentities.Where(i => i.CandidateId == source.Id).ToListAsync(ct))
        {
            if (identity.Kind == IdentityKind.Name && targetNames.Contains(identity.Value)) db.CandidateIdentities.Remove(identity);
            else identity.ReassignTo(target.Id);
        }

        await db.SaveChangesAsync(ct);
        return (target, sourceFiles.Select(f => f.FileId).ToList());
    }

    /// <summary>Область злиття має покривати підрозділи всіх заявок обох кандидатів (або бути «все»), інакше — 404.</summary>
    private async Task EnsureMergeScopeCoversBoth(Candidate target, Candidate source, CancellationToken ct)
    {
        var allowed = await scope.DepartmentIds(RecruitingPermissions.CandidateMerge, ct);
        if (allowed.Unrestricted) return;
        var ids = new[] { target.Id, source.Id };
        var departments = await db.Applications.AsNoTracking().Where(a => ids.Contains(a.CandidateId))
            .Select(a => a.DepartmentId).Distinct().ToListAsync(ct);
        if (departments.Any(d => !allowed.DepartmentIds.Contains(d)))
            throw new NotFoundException("candidate_not_found", "Кандидата не знайдено.");
    }
}

// ---- Файли ----

public sealed record UploadCandidateFileCommand(Guid CandidateId, Stream Content, string Name, string ContentType, string Kind)
    : ICommand<CandidateFileDto>;

internal sealed class UploadCandidateFileValidator : AbstractValidator<UploadCandidateFileCommand>
{
    public UploadCandidateFileValidator() =>
        RuleFor(x => x.Kind).Must(k => k is CandidateFileKind.Resume or CandidateFileKind.Other)
            .WithMessage("Тип файлу має бути resume або other.");
}

internal sealed class UploadCandidateFileHandler(RecruitingDbContext db, Visibility visibility, IFileStore files)
    : ICommandHandler<UploadCandidateFileCommand, CandidateFileDto>
{
    public async Task<CandidateFileDto> Handle(UploadCandidateFileCommand command, CancellationToken ct)
    {
        var candidate = await visibility.Candidate(command.CandidateId, RecruitingPermissions.CandidateWrite, ct);
        if (candidate.MergedIntoId is not null)
            throw new AppException("candidate_already_merged", "Кандидата об'єднано з іншим записом: додайте файл до нього.", 409);

        var stored = await files.Save(new FileOwner(RecruitingFileOwner.Module, RecruitingFileOwner.Candidate, candidate.Id),
            command.Content, command.Name, command.ContentType, ct);
        var link = new CandidateFile(candidate.Id, stored.Id, command.Kind);
        try
        {
            db.CandidateFiles.Add(link);
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            await files.Delete(stored.Id, CancellationToken.None);
            throw;
        }
        return link.ToDto(stored);
    }
}

public static class RecruitingFileOwner
{
    public const string Module = "Recruiting";
    public const string Candidate = "candidate";
}

// ---- Довідники ----

public sealed record ListStagesQuery : IQuery<IReadOnlyList<StageDto>>;

internal sealed class ListStagesHandler(RecruitingDbContext db) : IQueryHandler<ListStagesQuery, IReadOnlyList<StageDto>>
{
    public async Task<IReadOnlyList<StageDto>> Handle(ListStagesQuery query, CancellationToken ct) =>
        (await db.Stages.AsNoTracking().Where(s => s.IsActive).OrderBy(s => s.SortOrder).ToListAsync(ct)).Select(s => s.ToDto()).ToList();
}

public sealed record ListSourcesQuery : IQuery<IReadOnlyList<SourceDto>>;

internal sealed class ListSourcesHandler(RecruitingDbContext db) : IQueryHandler<ListSourcesQuery, IReadOnlyList<SourceDto>>
{
    public async Task<IReadOnlyList<SourceDto>> Handle(ListSourcesQuery query, CancellationToken ct) =>
        (await db.Sources.AsNoTracking().Where(s => s.IsActive).OrderBy(s => s.SortOrder).ToListAsync(ct))
        .Select(s => new SourceDto(s.Code, s.Name)).ToList();
}
