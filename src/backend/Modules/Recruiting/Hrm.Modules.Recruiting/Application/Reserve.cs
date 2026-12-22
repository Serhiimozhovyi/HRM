using FluentValidation;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Modules.Recruiting.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Recruiting.Application;

// ---- Кадровий резерв (Q-117 — внесення, Q-120 — вихід, фільтр і строк) ----

public static class ReserveRules
{
    /// <summary>Скільки київських діб кандидат у резерві: день внесення — 0. Не в резерві — <c>null</c>.</summary>
    public static int? Days(DateTimeOffset? since, DateTimeOffset now) =>
        since is { } from ? Math.Max(0, KyivCalendar.DateOf(now).DayNumber - KyivCalendar.DateOf(from).DayNumber) : null;
}

/// <summary>Подія резерву в картці кандидата. <see cref="Action"/>: added, applications_closed, removed; причина — лише для виходу.</summary>
public sealed record ReserveEventDto(string Action, DateTimeOffset At, string? ByName, [property: Sensitive] string? Reason);

/// <summary>Внесення в резерв і вихід з нього: одні й ті самі правила для картки й масової дії.</summary>
internal sealed class CandidateReserve(RecruitingDbContext db, IAccessDirectory access, Visibility visibility, ICurrentUser user, TimeProvider time)
{
    public const string WithdrawReason = "Кандидата переведено в кадровий резерв";

    /// <summary>Право на внесення й на вихід — те саме; завершення наймів додатково потребує права вести воронку.</summary>
    public static string[] Permissions(string? mode) => mode == ReserveModes.CloseApplications
        ? [RecruitingPermissions.CandidateWrite, RecruitingPermissions.ApplicationMove]
        : [RecruitingPermissions.CandidateWrite];

    public async Task<(bool Entered, int Closed)> Enter(Guid candidateId, string mode, Guid? operationId, CancellationToken ct)
    {
        var candidate = await Load(candidateId, ct);
        var now = time.GetUtcNow();

        // Закриваються лише видимі користувачу активні найми, які він має право рухати; чужі найми кандидата не чіпаємо й не лічимо.
        var closed = 0;
        if (mode == ReserveModes.CloseApplications)
        {
            var visibleIds = await (await visibility.Applications(RecruitingPermissions.ApplicationMove, ct))
                .Where(a => a.CandidateId == candidateId && a.Status == ApplicationStatus.Active).Select(a => a.Id).ToListAsync(ct);
            var applications = await db.Applications.Where(a => visibleIds.Contains(a.Id)).ToListAsync(ct);
            var vacancies = await db.Vacancies.AsNoTracking().Where(v => applications.Select(a => a.VacancyId).Contains(v.Id))
                .ToDictionaryAsync(v => v.Id, ct);
            foreach (var application in applications)
            {
                var transition = application.Withdraw(now, user.UserId, WithdrawReason, await Context.For(db, access, vacancies[application.VacancyId], false, ct));
                application.SetBulkOperation(operationId);
                transition.SetBulkOperation(operationId);
                db.Transitions.Add(transition);
                closed++;
            }
            await OfferClosing.Cancel(db, visibleIds, now, ct);
        }

        var entered = candidate.EnterReserve(now);
        if (entered) db.ReserveEntries.Add(new ReserveEntry(candidateId, ReserveActions.Added, mode, closed, operationId));
        else if (closed > 0) db.ReserveEntries.Add(new ReserveEntry(candidateId, ReserveActions.ApplicationsClosed, mode, closed, operationId));
        await db.SaveChangesAsync(ct);
        return (entered, closed);
    }

    /// <summary>Вихід із резерву: найми кандидата не змінюються, у <c>reserve_entry</c> — хто, коли й причина. Не в резерві — <c>false</c>.</summary>
    public async Task<bool> Leave(Guid candidateId, string? reason, Guid? operationId, CancellationToken ct)
    {
        var candidate = await Load(candidateId, ct);
        if (!candidate.LeaveReserve()) return false;
        db.ReserveEntries.Add(ReserveEntry.Leave(candidateId, reason, operationId));
        await db.SaveChangesAsync(ct);
        return true;
    }

    private async Task<Candidate> Load(Guid candidateId, CancellationToken ct)
    {
        var candidate = await visibility.Candidate(candidateId, RecruitingPermissions.CandidateWrite, ct);
        return candidate.MergedIntoId is null ? candidate
            : throw new AppException("candidate_already_merged", "Кандидата об'єднано з іншим записом: оберіть основний запис.", 409);
    }
}

public sealed record EnterReserveCommand(Guid CandidateId, string? Mode) : ICommand<CandidateDto>;

internal sealed class EnterReserveValidator : AbstractValidator<EnterReserveCommand>
{
    public EnterReserveValidator() =>
        RuleFor(x => x.Mode).Must(m => m is not null && ReserveModes.All.Contains(m)).WithMessage($"Вкажіть режим резерву: {string.Join(" або ", ReserveModes.All)}.");
}

internal sealed class EnterReserveHandler(RecruitingDbContext db, CandidateReserve reserve, Visibility visibility, CandidateViews views, ICurrentUser user)
    : ICommandHandler<EnterReserveCommand, CandidateDto>
{
    public async Task<CandidateDto> Handle(EnterReserveCommand command, CancellationToken ct)
    {
        if (CandidateReserve.Permissions(command.Mode).Any(p => !user.Has(p))) throw new ForbiddenException();
        await ReserveConcurrency.Guard(() => reserve.Enter(command.CandidateId, command.Mode!, null, ct));
        db.ChangeTracker.Clear();
        return await views.Build(await visibility.Candidate(command.CandidateId, RecruitingPermissions.CandidateRead, ct), ct);
    }
}

public sealed record LeaveReserveCommand(Guid CandidateId, [property: Sensitive] string? Reason) : ICommand<CandidateDto>;

internal sealed class LeaveReserveValidator : AbstractValidator<LeaveReserveCommand>
{
    public LeaveReserveValidator() => RuleFor(x => x.Reason).MaximumLength(ReserveEntry.ReasonMax).WithMessage($"Причина не може бути довшою за {ReserveEntry.ReasonMax} символів.");
}

/// <summary>Вихід із картки. Повтор (кандидата вже вивели) повертає картку й нічого не змінює.</summary>
internal sealed class LeaveReserveHandler(RecruitingDbContext db, CandidateReserve reserve, Visibility visibility, CandidateViews views)
    : ICommandHandler<LeaveReserveCommand, CandidateDto>
{
    public async Task<CandidateDto> Handle(LeaveReserveCommand command, CancellationToken ct)
    {
        await ReserveConcurrency.Guard(() => reserve.Leave(command.CandidateId, command.Reason, null, ct));
        db.ChangeTracker.Clear();
        return await views.Build(await visibility.Candidate(command.CandidateId, RecruitingPermissions.CandidateRead, ct), ct);
    }
}

internal static class ReserveConcurrency
{
    public static async Task Guard<T>(Func<Task<T>> action)
    {
        try { await action(); }
        catch (DbUpdateConcurrencyException)
        {
            throw new AppException("concurrent_update", "Дані змінено паралельно. Оновіть сторінку й повторіть дію.", 409);
        }
    }
}
