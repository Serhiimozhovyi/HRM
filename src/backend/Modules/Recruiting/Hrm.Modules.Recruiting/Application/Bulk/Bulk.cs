using Hrm.Modules.Access.Contracts;
using System.Data;
using FluentValidation;
using FluentValidation.Results;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Modules.Recruiting.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Hrm.Modules.Recruiting.Application;

public sealed record RunCandidateBulkCommand(CandidateBulkRequest Request) : ICommand<BulkResultDto>;

/// <summary>Перевірка форми масової дії без звернень до БД (код етапу, вакансію й область перевіряє обробник).</summary>
public static class BulkRequestRules
{
    public static IReadOnlyList<ValidationFailure> Validate(CandidateBulkRequest request)
    {
        var errors = new List<ValidationFailure>();
        void Fail(string field, string message) => errors.Add(new ValidationFailure(field, message));
        if (!BulkActions.All.Contains(request.Action ?? ""))
            Fail("action", $"Допустимі дії: {string.Join(", ", BulkActions.All)}.");
        var selection = request.Selection;
        if (selection is null) { Fail("selection", "Вкажіть вибір: ids або умову з expectedTotal."); return errors; }

        if (selection.Ids is not null)
        {
            if (selection.Ids.Count == 0) Fail("selection.ids", "Вкажіть хоча б одного кандидата.");
            if (selection.ExpectedTotal is not null || selection.Filter is not null || selection.ViewId is not null
                || !string.IsNullOrEmpty(selection.Q) || selection.ExcludeIds is { Count: > 0 })
                Fail("selection", "Вибір — або ids, або умова з expectedTotal, але не обидва.");
        }
        else
        {
            if (selection.ExcludeIds is { Count: > BulkSettings.HardMax })
                Fail("selection.excludeIds", $"Виключити можна не більше {BulkSettings.HardMax} кандидатів.");
            if (selection.ExpectedTotal is not { } expected || expected < 0)
                Fail("selection.expectedTotal", "Для вибору за умовою вкажіть expectedTotal — кількість, яку бачив користувач.");
            errors.AddRange(CandidateFilterRules.Validate(selection.Filter, "selection.filter"));
        }

        var p = request.Params;
        switch (request.Action)
        {
            case BulkActions.AddToVacancy:
                if (p?.VacancyId is null) Fail("params.vacancyId", "Вкажіть вакансію.");
                break;
            case BulkActions.MoveStage:
                if (p?.VacancyId is null) Fail("params.vacancyId", "Вкажіть вакансію.");
                if (string.IsNullOrWhiteSpace(p?.Stage)) Fail("params.stage", "Вкажіть етап.");
                if (p?.Stage == StageCodes.Rejected && string.IsNullOrWhiteSpace(p.RejectReason)) Fail("params.rejectReason", "Вкажіть причину відмови.");
                break;
            case BulkActions.MoveToReserve:
                // Режиму за замовчуванням немає: наслідок (завершення наймів) мусить вибрати людина (Q-117).
                if (p?.ReserveMode is null || !ReserveModes.All.Contains(p.ReserveMode))
                    Fail("params.reserveMode", $"Вкажіть режим резерву: {string.Join(" або ", ReserveModes.All)}.");
                break;
        }
        if (p?.Comment is { Length: > 2000 }) Fail("params.comment", "Коментар не може бути довшим за 2000 символів.");
        if (p?.RejectReason is { Length: > 1000 }) Fail("params.rejectReason", "Причина не може бути довшою за 1000 символів.");
        return errors;
    }
}

internal sealed class RunCandidateBulkValidator : AbstractValidator<RunCandidateBulkCommand>
{
    public RunCandidateBulkValidator() =>
        RuleFor(x => x.Request).Custom((request, context) =>
        {
            foreach (var error in BulkRequestRules.Validate(request)) context.AddFailure(error);
        });
}

internal sealed class RunCandidateBulkHandler(
    RecruitingDbContext db, CandidateSearchEngine engine, SavedViewStore views, ISettings settings,
    ICurrentUser user, TimeProvider time, BulkRunner runner)
    : ICommandHandler<RunCandidateBulkCommand, BulkResultDto>
{
    public async Task<BulkResultDto> Handle(RunCandidateBulkCommand command, CancellationToken ct)
    {
        var request = command.Request;
        var selection = request.Selection!;
        var parameters = request.Params ?? new BulkParams(null, null, null, null, null, null);

        // Дозвіл дії перевіряємо до будь-якої обробки; область — на кожному записі.
        var required = request.Action switch
        {
            BulkActions.MoveStage => [RecruitingPermissions.ApplicationMove],
            BulkActions.MoveToReserve when parameters.ReserveMode == ReserveModes.CloseApplications =>
                [RecruitingPermissions.CandidateWrite, RecruitingPermissions.ApplicationMove],
            _ => new[] { RecruitingPermissions.CandidateWrite }
        };
        if (user.UserId is not { } me || required.Any(p => !user.Has(p))) throw new ForbiddenException();

        var max = Math.Clamp(await settings.Get(BulkSettings.Max, BulkSettings.DefaultMax, ct), 1, BulkSettings.HardMax);
        var filterJson = "{}";
        var hasQuery = false;
        List<Guid> ids;
        string kind;
        if (selection.Ids is { } requested)
        {
            kind = BulkSelectionKinds.Ids;
            ids = requested.Distinct().Order().ToList();
            if (ids.Count > max) throw TooLarge(ids.Count);
        }
        else
        {
            kind = BulkSelectionKinds.Filter;
            var term = SearchTermParser.Parse(selection.Q);
            hasQuery = term is not null;
            var view = selection.ViewId is { } viewId ? await views.Resolve(viewId, ct) : null;
            var plan = await engine.Plan(selection.Filter ?? view?.Filter, term, ct);
            filterJson = ViewJson.Write(plan.Filter);
            ids = await Select(plan, selection.ExpectedTotal!.Value, (selection.ExcludeIds ?? []).Distinct().ToList(), max, ct);
        }
        var target = await runner.Prepare(request.Action, parameters, ct);

        var operation = new BulkOperation(request.Action, me, kind, filterJson, hasQuery, ParamsJson(parameters), ids.Count);
        db.BulkOperations.Add(operation);
        await db.SaveChangesAsync(ct);
        var operationId = operation.Id;
        db.ChangeTracker.Clear();

        var items = new List<BulkItemResultDto>(ids.Count);
        var messages = new SortedDictionary<string, string>(StringComparer.Ordinal);
        try
        {
            foreach (var id in ids)
            {
                var (item, message) = await runner.Run(request.Action, id, parameters, target, operationId, ct);
                items.Add(item);
                if (message is not null) messages.TryAdd(item.Code, message);
            }
        }
        catch
        {
            // Непередбачена помилка або зупинка процесу: уже оброблені записи лишаються, операція позначається як перервана.
            await Finish(operationId, items, BulkStatuses.Failed, CancellationToken.None);
            throw;
        }
        await Finish(operationId, items, BulkStatuses.Done, ct);
        return new BulkResultDto(operationId, ids.Count, items.Count(i => i.Ok), items.Count(i => !i.Ok), items, messages);
    }

    /// <summary>
    /// Кількість для звірки з <c>expectedTotal</c> і id до обробки читаються в одній транзакції REPEATABLE READ, тобто з одного знімка:
    /// кандидат, доданий між підрахунком і вибіркою, не потрапить у дію, про яку користувач не знав. <c>excludeIds</c> віднімаються в SQL;
    /// id читаються не більше <paramref name="max"/> + 1.
    /// </summary>
    private async Task<List<Guid>> Select(SearchPlan plan, int expectedTotal, List<Guid> excluded, int max, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var total = await engine.Candidates(plan).CountAsync(ct);
        if (total != expectedTotal)
            throw new AppException("selection_changed", "Склад вибірки змінився: перегляньте нову кількість і підтвердіть дію ще раз.", 409,
                new Dictionary<string, object?> { ["total"] = total });
        var remaining = engine.Candidates(plan).Where(c => !excluded.Contains(c.Id));
        var ids = await remaining.OrderBy(c => c.Id).Select(c => c.Id).Take(max + 1).ToListAsync(ct);
        if (ids.Count > max) throw TooLarge(await remaining.CountAsync(ct));
        await tx.CommitAsync(ct);
        return ids;
    }

    private async Task Finish(Guid operationId, List<BulkItemResultDto> items, string status, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var operation = await db.BulkOperations.FirstAsync(o => o.Id == operationId, ct);
        operation.Finish(items.Count(i => i.Ok), items.Count(i => !i.Ok), status, time.GetUtcNow());
        await db.SaveChangesAsync(ct);
    }

    private static AppException TooLarge(int total) =>
        new("bulk_too_large", "Забагато записів для однієї дії: звузьте вибірку.", 422, new Dictionary<string, object?> { ["total"] = total });

    /// <summary>Параметри в журнал операції без коментаря й причини відмови: вони зберігаються в переходах.</summary>
    private static string ParamsJson(BulkParams p) => ViewJson.Write(new { p.VacancyId, p.Stage, p.SendLetter, p.ReserveMode });
}

/// <summary>Спільні для всіх записів дані дії, перевірені один раз.</summary>
internal sealed record BulkTarget(Vacancy? Vacancy, PipelineStage? Stage);

/// <summary>
/// Обробка одного кандидата масової дії. Кожен запис — окрема транзакція (<c>SaveChanges</c>) з тими самими перевірками, що й одинична
/// дія; помилка запису стає рядком результату й не зупиняє інші.
/// </summary>
internal sealed class BulkRunner(
    RecruitingDbContext db, IAccessDirectory access, Visibility visibility, ApplicationStarter starter, ApplicationMover mover, ICurrentUser user, TimeProvider time)
{
    public const string ReserveReason = "Кандидата переведено в кадровий резерв";

    public async Task<BulkTarget> Prepare(string action, BulkParams p, CancellationToken ct)
    {
        switch (action)
        {
            case BulkActions.AddToVacancy:
                return new BulkTarget(await visibility.Vacancy(p.VacancyId!.Value, RecruitingPermissions.CandidateWrite, ct), null);
            case BulkActions.MoveStage:
                var vacancy = await visibility.Vacancy(p.VacancyId!.Value, RecruitingPermissions.ApplicationMove, ct);
                var stage = await db.Stages.AsNoTracking().FirstOrDefaultAsync(s => s.Code == p.Stage && s.IsActive, ct)
                    ?? throw new NotFoundException("stage_not_found", "Етап не знайдено.");
                return new BulkTarget(vacancy, stage);
            default:
                return new BulkTarget(null, null);
        }
    }

    /// <summary>Рядок результату й текст його коду (<c>null</c> для <c>ok</c>): тексти йдуть у відповідь один раз на код.</summary>
    public async Task<(BulkItemResultDto Item, string? Message)> Run(
        string action, Guid candidateId, BulkParams p, BulkTarget target, Guid operationId, CancellationToken ct)
    {
        try
        {
            return action switch
            {
                BulkActions.AddToVacancy => await AddToVacancy(candidateId, p, target, operationId, ct),
                BulkActions.MoveStage => await MoveStage(candidateId, p, target, operationId, ct),
                _ => await MoveToReserve(candidateId, p, operationId, ct)
            };
        }
        catch (NotFoundException ex) when (ex.Code == "candidate_not_found")
        {
            // Чужий і неіснуючий кандидат неможливо розрізнити.
            return Fail(candidateId, "not_found", "Кандидата не знайдено.");
        }
        catch (AppException ex)
        {
            return Fail(candidateId, ex.Code, ex.Message);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Fail(candidateId, "concurrent_update", "Дані змінено паралельно: повторіть дію для цього кандидата.");
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return Fail(candidateId, "application_exists", "Кандидат уже доданий на цю вакансію.");
        }
        finally
        {
            // Наступний запис починає з чистого контексту: невдала зміна не лишається в трекері.
            db.ChangeTracker.Clear();
        }
    }

    private static (BulkItemResultDto, string?) Fail(Guid id, string code, string message) => (new(id, false, code), message);

    private static (BulkItemResultDto, string?) Ok(Guid id) => (new(id, true, "ok"), null);

    private async Task<(BulkItemResultDto, string?)> AddToVacancy(Guid candidateId, BulkParams p, BulkTarget target, Guid operationId, CancellationToken ct)
    {
        var candidate = await visibility.Candidate(candidateId, RecruitingPermissions.CandidateWrite, ct);
        // Вакансію перечитуємо: її могли закрити посеред операції.
        var vacancy = await db.Vacancies.AsNoTracking().FirstAsync(v => v.Id == target.Vacancy!.Id, ct);
        await starter.Start(vacancy, candidate, p.SendLetter ?? true, ct, operationId);
        return Ok(candidateId);
    }

    private async Task<(BulkItemResultDto, string?)> MoveStage(Guid candidateId, BulkParams p, BulkTarget target, Guid operationId, CancellationToken ct)
    {
        await visibility.Candidate(candidateId, RecruitingPermissions.CandidateRead, ct);
        var applicationId = await db.Applications.AsNoTracking()
            .Where(a => a.CandidateId == candidateId && a.VacancyId == target.Vacancy!.Id).Select(a => (Guid?)a.Id).FirstOrDefaultAsync(ct)
            ?? throw new AppException("application_not_found", "Кандидат не має найму на цій вакансії.", 404);
        var application = await visibility.Application(applicationId, RecruitingPermissions.ApplicationMove, ct);
        await mover.Move(application, target.Stage!, p.Comment, p.SendLetter ?? true, p.RejectReason, operationId, ct);
        return Ok(candidateId);
    }

    private async Task<(BulkItemResultDto, string?)> MoveToReserve(Guid candidateId, BulkParams p, Guid operationId, CancellationToken ct)
    {
        var candidate = await visibility.Candidate(candidateId, RecruitingPermissions.CandidateWrite, ct);
        if (candidate.MergedIntoId is not null)
            throw new AppException("candidate_already_merged", "Кандидата об'єднано з іншим записом: оберіть основний запис.", 409);
        var now = time.GetUtcNow();
        var close = p.ReserveMode == ReserveModes.CloseApplications;

        // Закриваються лише видимі користувачу активні найми, які він має право рухати; чужі найми кандидата не чіпаємо й не лічимо.
        var closed = 0;
        if (close)
        {
            var visibleIds = await (await visibility.Applications(RecruitingPermissions.ApplicationMove, ct))
                .Where(a => a.CandidateId == candidateId && a.Status == ApplicationStatus.Active).Select(a => a.Id).ToListAsync(ct);
            var applications = await db.Applications.Where(a => visibleIds.Contains(a.Id)).ToListAsync(ct);
            var vacancies = await db.Vacancies.AsNoTracking().Where(v => applications.Select(a => a.VacancyId).Contains(v.Id))
                .ToDictionaryAsync(v => v.Id, ct);
            foreach (var application in applications)
            {
                var transition = application.Withdraw(now, user.UserId, ReserveReason, await Context.For(db, access, vacancies[application.VacancyId], false, ct));
                application.SetBulkOperation(operationId);
                transition.SetBulkOperation(operationId);
                db.Transitions.Add(transition);
                closed++;
            }
            await OfferClosing.Cancel(db, visibleIds, now, ct);
        }

        var entered = candidate.EnterReserve(now);
        if (entered) db.ReserveEntries.Add(new ReserveEntry(candidateId, ReserveActions.Added, p.ReserveMode, closed, operationId));
        else if (closed > 0) db.ReserveEntries.Add(new ReserveEntry(candidateId, ReserveActions.ApplicationsClosed, p.ReserveMode, closed, operationId));
        await db.SaveChangesAsync(ct);
        return entered
            ? (new BulkItemResultDto(candidateId, true, "ok", closed), null)
            : (new BulkItemResultDto(candidateId, true, "already_in_reserve", closed), "Кандидат уже в резерві.");
    }
}

public sealed record GetCandidateBulkOperationQuery(Guid Id) : IQuery<CandidateBulkOperationDto>;

internal sealed class GetCandidateBulkOperationHandler(RecruitingDbContext db, ICurrentUser user)
    : IQueryHandler<GetCandidateBulkOperationQuery, CandidateBulkOperationDto>
{
    public const string AuditReadAll = "audit.read.all";

    public async Task<CandidateBulkOperationDto> Handle(GetCandidateBulkOperationQuery query, CancellationToken ct)
    {
        var row = await db.BulkOperations.AsNoTracking().FirstOrDefaultAsync(o => o.Id == query.Id, ct);
        // Чужа й неіснуюча операція неможливо розрізнити; бачить автор і той, хто читає весь журнал.
        if (row is null || (row.ByUserId != user.UserId && !user.Has(AuditReadAll)))
            throw new NotFoundException("bulk_operation_not_found", "Операцію не знайдено.");
        return new CandidateBulkOperationDto(row.Id, row.Action, row.Status, row.SelectionKind, row.HasQuery, row.Total, row.Succeeded, row.Failed,
            row.ByUserId, row.CreatedAt, row.FinishedAt);
    }
}
