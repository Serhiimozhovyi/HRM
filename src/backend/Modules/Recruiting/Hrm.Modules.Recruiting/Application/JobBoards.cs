using FluentValidation;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Modules.Recruiting.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.Recruiting.Application;

// Автоматична публікація вакансій на сайтах (БВ-6, Q-19, ADR-0038): порт IJobBoard, по адаптеру на сайт (ADR-0011).
// Поки адаптер сайту manual, рекрутер публікує сам і вносить посилання. Справжні адаптери — після корпоративних доступів.

/// <summary>Оголошення для сайту. <see cref="Key"/> сталий: повторна публікація з тим самим ключем має повернути наявне оголошення, а не друге.</summary>
internal sealed record JobAd(Guid Key, string Title, string Text);

internal sealed record JobAdRef(string ExternalId, string Url);

/// <summary>Сайт свідомо відмовив (правила, баланс, розмір тексту): повтор без змін не допоможе. Повідомлення побачить рекрутер.</summary>
internal sealed class JobBoardRejectedException(string message) : Exception(message);

internal interface IJobBoard
{
    string SiteCode { get; }
    Task<JobAdRef> Publish(JobAd ad, CancellationToken ct);

    /// <summary>true — оголошення на сайті діє; false — сайт його зняв або строк минув.</summary>
    Task<bool> IsLive(string externalId, CancellationToken ct);

    /// <summary>Знімає оголошення; уже зняте — не помилка.</summary>
    Task Close(string externalId, CancellationToken ct);
}

/// <summary>
/// Заглушка сайту (лише Local, CI, Testing і з <c>AllowStub=true</c>): вигадане посилання, назовні нічого не йде. Позначки в тексті імітують
/// відповіді сайту: <c>[stub-fail]</c> — збій, <c>[stub-reject]</c> — відмова, <c>[stub-removed]</c> — оголошення згодом знято.
/// </summary>
internal sealed class StubJobBoard(string siteCode) : IJobBoard
{
    private const string Removed = "STUB-REMOVED-";
    public string SiteCode => siteCode;

    public Task<JobAdRef> Publish(JobAd ad, CancellationToken ct)
    {
        if (ad.Text.Contains("[stub-fail]")) throw new HttpRequestException("Заглушка сайту: вигаданий збій.");
        if (ad.Text.Contains("[stub-reject]")) throw new JobBoardRejectedException("Сайт відхилив оголошення: текст не відповідає правилам.");
        return Task.FromResult(new JobAdRef($"{(ad.Text.Contains("[stub-removed]") ? Removed : "STUB-")}{ad.Key:N}", $"https://{siteCode}.example.com/stub/{ad.Key:N}"));
    }

    public Task<bool> IsLive(string externalId, CancellationToken ct) => Task.FromResult(!externalId.StartsWith(Removed, StringComparison.Ordinal));
    public Task Close(string externalId, CancellationToken ct) => Task.CompletedTask;
}

public sealed record JobBoardSite(string Code, string Name);

/// <summary>Сайти з БВ-6 і вибір адаптера кожного — лише конфігурація (<c>Recruiting:JobBoards:Sites:{код}</c>, типово <c>manual</c>).</summary>
public static class JobBoardSites
{
    public const string AllowStubKey = "Recruiting:JobBoards:AllowStub";

    public static readonly IReadOnlyList<JobBoardSite> All =
    [
        new("work-ua", "Work.ua"), new("robota-ua", "Robota.ua"), new("linkedin", "LinkedIn"),
        new("facebook", "Facebook"), new("instagram", "Instagram"), new("latifundist", "Latifundist")
    ];

    public static string Key(string code) => $"Recruiting:JobBoards:Sites:{code}";

    public static bool IsStub(IConfiguration configuration, string code) => StubAdapters.Value(configuration, Key(code)) == StubAdapters.Stub;

    public static string? Error(IConfiguration configuration, string environment) =>
        All.Select(s => StubAdapters.Error(configuration, environment, Key(s.Code), AllowStubKey, "сайт чекає корпоративного доступу (Q-19)")).FirstOrDefault(e => e is not null);
}

public static class JobBoardSettings
{
    /// <summary>Коди сайтів через кому, куди нова вакансія йде одразу після погодження заявки. Порожньо — публікує рекрутер.</summary>
    public const string AutoSites = "recruiting.job-boards.auto-sites";

    public static IReadOnlyList<string> Parse(string value) =>
        [.. value.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(v => v.ToLowerInvariant()).Distinct()];
}

/// <summary>Без жодного підключеного сайту тогл <c>recruiting.job-boards</c> не вмикається (409).</summary>
internal sealed class JobBoardGuard(IEnumerable<IJobBoard> boards) : IFeatureGuard
{
    public Task EnsureCanEnable(string key, CancellationToken ct = default) =>
        key == RecruitingFeatureKeys.JobBoards && !boards.Any()
            ? throw new AppException("job_boards_not_connected", "Жодного сайту вакансій ще не підключено: потрібні корпоративні доступи.", 409)
            : Task.CompletedTask;
}

/// <summary>Єдине місце, де HRM звертається до сайтів: подія ставить дію одразу, джоба повторює невдалі.</summary>
internal sealed class JobBoardPublisher(
    RecruitingDbContext db, IEnumerable<IJobBoard> boards, IFeatureToggles toggles, TimeProvider time, ILogger<JobBoardPublisher> logger)
{
    /// <summary>Виконує дію, якої чекає оголошення; для опублікованого — звіряє стан. Повертає true, якщо оголошення змінилося.</summary>
    public async Task<bool> Process(Guid publicationId, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Рядок під замком: подія й джоба не публікують те саме оголошення двічі.
        var publication = await db.Publications.FromSql($"select *, xmin from recruit.vacancy_publication where id = {publicationId} for update").FirstOrDefaultAsync(ct);
        if (publication?.SiteCode is null) return false;
        var now = time.GetUtcNow();
        var vacancy = await db.Vacancies.AsNoTracking().FirstAsync(v => v.Id == publication.VacancyId, ct);
        if (!vacancy.IsOpen && publication.Status is PublicationStatuses.Queued or PublicationStatuses.Published) publication.RequestClose(now);
        var changed = await Act(publication, vacancy, now, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return changed;
    }

    private async Task<bool> Act(VacancyPublication p, Vacancy vacancy, DateTimeOffset now, CancellationToken ct)
    {
        if (p.Status is not (PublicationStatuses.Queued or PublicationStatuses.Closing or PublicationStatuses.Published)) return true;
        // Повторна доставка події не випереджає призначену паузу між спробами.
        if (p.NextAttemptAt > now) return false;
        // Вимкнений тогл зупиняє нові оголошення, але не зняття вже опублікованих.
        if (p.Status == PublicationStatuses.Queued && !await toggles.IsEnabled(RecruitingFeatureKeys.JobBoards, ct)) return false;
        try
        {
            var board = boards.FirstOrDefault(b => b.SiteCode == p.SiteCode) ?? throw new JobBoardRejectedException("Сайт більше не підключено до HRM.");
            switch (p.Status)
            {
                case PublicationStatuses.Queued:
                    var ad = await board.Publish(new JobAd(p.Id, vacancy.Title, p.Text ?? ""), ct);
                    p.Published(ad.ExternalId, ad.Url, KyivCalendar.DateOf(now), now);
                    break;
                case PublicationStatuses.Closing:
                    await board.Close(p.ExternalId!, ct);
                    p.Closed(now);
                    break;
                default:
                    if (await board.IsLive(p.ExternalId!, ct)) { p.Confirmed(now); return false; }
                    p.Closed(now, "Сайт зняв оголошення або минув його строк.");
                    p.Alert(vacancy);
                    break;
            }
            return true;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Сайт {Site}: дія {Status} для оголошення {PublicationId} не вдалася: {Error}", p.SiteCode, p.Status, p.Id, ex.GetType().Name);
            // Не вдалося лише звірити стан: оголошення лишається опублікованим, звіримо наступного разу.
            if (p.Status == PublicationStatuses.Published) return false;
            if (p.Fail(ex is JobBoardRejectedException ? ex.Message : "Сайт не відповів. HRM повторить спробу.", ex is JobBoardRejectedException, now)) p.Alert(vacancy);
            return true;
        }
    }
}

internal sealed class VacancyPublicationRequestedHandler(JobBoardPublisher publisher) : IIntegrationEventHandler<VacancyPublicationRequested>
{
    public Task Handle(VacancyPublicationRequested evt, CancellationToken ct) => publisher.Process(evt.PublicationId, ct);
}

/// <summary>Заявку погоджено: нова вакансія йде на сайти з налаштування <see cref="JobBoardSettings.AutoSites"/>.</summary>
internal sealed class AutoPublishHandler(RecruitingDbContext db, AdvertText adverts, IEnumerable<IJobBoard> boards, IFeatureToggles toggles, ISettings settings, TimeProvider time)
    : IIntegrationEventHandler<RequisitionApproved>
{
    public async Task Handle(RequisitionApproved evt, CancellationToken ct)
    {
        if (!await toggles.IsEnabled(RecruitingFeatureKeys.JobBoards, ct)) return;
        var wanted = JobBoardSettings.Parse(await settings.Get(JobBoardSettings.AutoSites, "", ct));
        var sites = JobBoardSites.All.Where(s => wanted.Contains(s.Code) && boards.Any(b => b.SiteCode == s.Code)).ToList();
        if (sites.Count == 0) return;
        var vacancy = await db.Vacancies.AsNoTracking().FirstOrDefaultAsync(v => v.Id == evt.VacancyId, ct);
        if (vacancy is not { IsOpen: true }) return;
        var taken = await db.Publications.AsNoTracking().Where(p => p.VacancyId == vacancy.Id && p.SiteCode != null).Select(p => p.SiteCode).ToListAsync(ct);
        var text = await adverts.For(vacancy, ct);
        var now = time.GetUtcNow();
        foreach (var site in sites.Where(s => !taken.Contains(s.Code)))
            db.Publications.Add(VacancyPublication.Queue(vacancy.Id, site.Code, site.Name, text, KyivCalendar.DateOf(now), now));
        await db.SaveChangesAsync(ct);
    }
}

internal sealed class JobBoardJobs(RecruitingDbContext db, JobBoardPublisher publisher, TimeProvider time, ILogger<JobBoardJobs> logger) : IJobBoardJobs
{
    private const int Batch = 200;

    public async Task<int> Sync(CancellationToken ct = default)
    {
        var now = time.GetUtcNow();
        var stale = now.AddDays(-1);
        var ids = await (from p in db.Publications.AsNoTracking()
                         join v in db.Vacancies.AsNoTracking() on p.VacancyId equals v.Id
                         where p.SiteCode != null
                               && (((p.Status == PublicationStatuses.Queued || p.Status == PublicationStatuses.Closing) && p.NextAttemptAt <= now)
                                   || (p.Status == PublicationStatuses.Published && (v.Status != VacancyStatus.Open || p.SyncedAt < stale)))
                         orderby p.NextAttemptAt, p.SyncedAt
                         select p.Id).Take(Batch).ToListAsync(ct);
        var changed = 0;
        foreach (var id in ids)
        {
            // Одне оголошення — одна транзакція: збій одного не зупиняє решту.
            db.ChangeTracker.Clear();
            try { if (await publisher.Process(id, ct)) changed++; }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Оголошення {PublicationId} не оброблено: {Error}", id, ex.GetType().Name);
            }
        }
        db.ChangeTracker.Clear();
        return changed;
    }
}

// ---- Дії рекрутера ----

/// <summary><paramref name="Connected"/> — HRM публікує сама; інакше рекрутер публікує вручну й вносить посилання.</summary>
public sealed record JobBoardDto(string Code, string Name, bool Connected);

public sealed record ListJobBoardsQuery : IQuery<IReadOnlyList<JobBoardDto>>;

internal sealed class ListJobBoardsHandler(IEnumerable<IJobBoard> boards) : IQueryHandler<ListJobBoardsQuery, IReadOnlyList<JobBoardDto>>
{
    public Task<IReadOnlyList<JobBoardDto>> Handle(ListJobBoardsQuery query, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<JobBoardDto>>([.. JobBoardSites.All.Select(s => new JobBoardDto(s.Code, s.Name, boards.Any(b => b.SiteCode == s.Code)))]);
}

public sealed record PublishVacancyCommand(Guid VacancyId, IReadOnlyList<string> Sites, string Text) : ICommand<IReadOnlyList<PublicationDto>>;

internal sealed class PublishVacancyValidator : AbstractValidator<PublishVacancyCommand>
{
    public PublishVacancyValidator(IEnumerable<IJobBoard> boards)
    {
        RuleFor(x => x.Sites).Must(s => s.Count > 0 && s.Distinct().Count() == s.Count && s.All(code => boards.Any(b => b.SiteCode == code)))
            .WithMessage("Оберіть підключені сайти, кожен один раз.");
        RuleFor(x => x.Text).NotEmpty().WithMessage("Додайте текст оголошення.")
            .MaximumLength(VacancyPublication.TextMax).WithMessage("Текст оголошення — до 20 000 символів.");
    }
}

internal sealed class PublishVacancyHandler(RecruitingDbContext db, Visibility visibility, ICurrentUser user, TimeProvider time)
    : ICommandHandler<PublishVacancyCommand, IReadOnlyList<PublicationDto>>
{
    public async Task<IReadOnlyList<PublicationDto>> Handle(PublishVacancyCommand command, CancellationToken ct)
    {
        var vacancy = await visibility.Vacancy(command.VacancyId, RecruitingPermissions.PublicationWrite, ct);
        if (!vacancy.IsOpen) throw new AppException("vacancy_closed", "Вакансію закрито: публікувати її вже не можна.", 409);
        var sites = JobBoardSites.All.Where(s => command.Sites.Contains(s.Code)).ToList();
        var taken = await db.Publications.AsNoTracking()
            .Where(p => p.VacancyId == vacancy.Id && p.SiteCode != null && p.Status != PublicationStatuses.Closed).Select(p => p.SiteCode).ToListAsync(ct);
        if (sites.Where(s => taken.Contains(s.Code)).Select(s => s.Name).ToList() is { Count: > 0 } busy) throw AlreadyThere(string.Join(", ", busy));
        var now = time.GetUtcNow();
        var rows = sites.Select(s => VacancyPublication.Queue(vacancy.Id, s.Code, s.Name, command.Text, KyivCalendar.DateOf(now), now)).ToList();
        db.Publications.AddRange(rows);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            throw AlreadyThere(string.Join(", ", sites.Select(s => s.Name)));
        }
        return [.. rows.Select(p => PublicationViews.Dto(p, user.Name))];
    }

    private static AppException AlreadyThere(string sites) =>
        new("publication_exists", $"Вакансія вже має оголошення: {sites}. Спершу зніміть його.", 409);
}

/// <summary><paramref name="Close"/> — зняти оголошення; інакше повторити невдалу дію.</summary>
public sealed record ChangePublicationCommand(Guid VacancyId, Guid PublicationId, bool Close) : ICommand<PublicationDto>;

internal sealed class ChangePublicationHandler(RecruitingDbContext db, Visibility visibility, IAccessDirectory access, TimeProvider time)
    : ICommandHandler<ChangePublicationCommand, PublicationDto>
{
    public Task<PublicationDto> Handle(ChangePublicationCommand command, CancellationToken ct) => Concurrency.Retry(db, async () =>
    {
        var vacancy = await visibility.Vacancy(command.VacancyId, RecruitingPermissions.PublicationWrite, ct);
        var publication = await db.Publications.FirstOrDefaultAsync(p => p.Id == command.PublicationId && p.VacancyId == vacancy.Id, ct)
                          ?? throw new NotFoundException("publication_not_found", "Оголошення не знайдено.");
        if (command.Close) publication.RequestClose(time.GetUtcNow());
        else publication.Retry(time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        var by = publication.CreatedBy is { } id ? (await access.GetUsers([id], ct)).FirstOrDefault()?.Name : null;
        return PublicationViews.Dto(publication, by);
    });
}
