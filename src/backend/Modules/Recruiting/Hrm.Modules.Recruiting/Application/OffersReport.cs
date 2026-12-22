using Hrm.Modules.Recruiting.Domain;
using Hrm.Modules.Recruiting.Infrastructure;
using Hrm.Platform.Analytics;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Recruiting.Application;

// ---- Звіт «Офери» (Q-342, варіант «б»), тогл recruiting.offer ----

/// <summary>
/// Офери, подані на погодження в періоді (дати за Києвом, включно). Одиниця — версія оферу: відхилений і прийнятий після поліпшення умов — це дві
/// відповіді. Сум, ПІБ і тексту причин немає. Область — як у самого оферу: керівник найму бачить лише свої вакансії.
/// </summary>
public sealed record OffersReportQuery(DateOnly? From, DateOnly? To, Guid? DepartmentId) : IQuery<OffersReportDto>;

/// <summary>
/// Підсумок групи. <see cref="Waiting"/> — надіслані без відповіді; <see cref="InProgress"/> — на погодженні або погоджені, ще не надіслані;
/// <see cref="Stopped"/> — повернуті чи скасовані. <see cref="AcceptedShare"/> — прийняті серед відповідей і спливлих строків;
/// <see cref="AvgDaysToAnswer"/> — від подання на погодження до відповіді кандидата. Обидва <c>null</c>, якщо даних менше за поріг малих груп
/// (<see cref="TooFew"/>) або немає взагалі.
/// </summary>
public sealed record OffersReportRowDto(
    int Submitted, int InProgress, int Waiting, int Accepted, int Declined, int Expired, int Stopped, double? AcceptedShare, double? AvgDaysToAnswer, bool TooFew);

public sealed record OffersReportDepartmentDto(Guid Id, string Name, OffersReportRowDto Row);

/// <summary>Причина відмови за видом; <c>unspecified</c> — відмову внесено без виду.</summary>
public sealed record OffersReportReasonDto(string Kind, int Count, double? Share);

/// <summary><see cref="Reasons"/> порожній і <see cref="ReasonsHidden"/> = <c>true</c>, якщо відмов менше за <see cref="MinGroup"/>.</summary>
public sealed record OffersReportDto(
    DateOnly From, DateOnly To, int MinGroup, OffersReportRowDto Total, IReadOnlyList<OffersReportDepartmentDto> ByDepartment,
    IReadOnlyList<OffersReportReasonDto> Reasons, bool ReasonsHidden, IReadOnlyList<AnalyticsRefDto> Departments);

public readonly record struct OfferFact(string Status, DateTimeOffset SubmittedAt, DateTimeOffset? RespondedAt, string? DeclineKind);

/// <summary>Чисті розрахунки звіту, без БД.</summary>
public static class OffersReportMath
{
    public const string Unspecified = "unspecified";

    public static OffersReportRowDto Row(IReadOnlyCollection<OfferFact> offers, int minGroup)
    {
        int Count(params string[] statuses) => offers.Count(o => statuses.Contains(o.Status));
        var (accepted, declined, expired) = (Count(OfferStatuses.Accepted), Count(OfferStatuses.Declined), Count(OfferStatuses.Expired));
        var finished = accepted + declined + expired;
        var answered = offers.Where(o => o.Status is OfferStatuses.Accepted or OfferStatuses.Declined && o.RespondedAt is not null)
            .Select(o => (o.RespondedAt!.Value - o.SubmittedAt).TotalDays).ToList();
        var shareHidden = SmallCellSuppression.Suppressed(finished, minGroup);
        var daysHidden = SmallCellSuppression.Suppressed(answered.Count, minGroup);
        return new OffersReportRowDto(offers.Count, Count(OfferStatuses.OnApproval, OfferStatuses.Approved), Count(OfferStatuses.Sent), accepted, declined, expired,
            Count(OfferStatuses.Returned, OfferStatuses.Cancelled), shareHidden ? null : AnalyticsMath.Percent(accepted, finished),
            daysHidden ? null : AnalyticsMath.Average(answered), finished > 0 && (shareHidden || daysHidden));
    }

    /// <summary>Причини відмов від найчастішої; приховані разом, коли відмов менше за поріг.</summary>
    public static (IReadOnlyList<OffersReportReasonDto> Rows, bool Hidden) Reasons(IReadOnlyCollection<OfferFact> offers, int minGroup)
    {
        var declined = offers.Where(o => o.Status == OfferStatuses.Declined).ToList();
        if (declined.Count == 0) return ([], false);
        if (SmallCellSuppression.Suppressed(declined.Count, minGroup)) return ([], true);
        return (declined.GroupBy(o => o.DeclineKind ?? Unspecified)
            .Select(g => new OffersReportReasonDto(g.Key, g.Count(), AnalyticsMath.Percent(g.Count(), declined.Count)))
            .OrderByDescending(r => r.Count).ThenBy(r => r.Kind, StringComparer.Ordinal).ToList(), false);
    }
}

internal sealed class OffersReportHandler(
    RecruitingDbContext db, Visibility visibility, IDataScope scope, ISettings settings, ICurrentUser user, TimeProvider time)
    : IQueryHandler<OffersReportQuery, OffersReportDto>
{
    public async Task<OffersReportDto> Handle(OffersReportQuery query, CancellationToken ct)
    {
        var (from, to) = AnalyticsPeriod.Resolve(query.From, query.To, time);
        var start = KyivCalendar.StartOf(from);
        var end = KyivCalendar.StartOf(to.AddDays(1));
        var min = await AnalyticsSettings.ReadMinGroup(settings, ct);

        // Обидва права: сам офер і кандидати (причина відмови — дані кандидата, C&B її не отримує).
        var candidates = await visibility.Applications(RecruitingPermissions.CandidateRead, ct);
        var offers = await visibility.Applications(RecruitingPermissions.OfferRead, ct);
        // Керівник найму (рішення без ведення воронки) — лише свої вакансії, як OfferAccess.Readable.
        var decides = await scope.DepartmentIds(RecruitingPermissions.DecisionWrite, ct);
        var runs = await scope.DepartmentIds(RecruitingPermissions.ApplicationMove, ct);
        List<Guid> decideIds = decides.DepartmentIds.ToList(), runIds = runs.DepartmentIds.ToList();
        var (me, person) = (user.UserId, user.EmployeeId);

        var rows = await (from o in db.Offers.AsNoTracking()
                          join a in offers on o.ApplicationId equals a.Id
                          join v in db.Vacancies.AsNoTracking() on a.VacancyId equals v.Id
                          join r in db.Requisitions.AsNoTracking() on v.RequisitionId equals r.Id
                          where o.SubmittedAt != null && o.SubmittedAt >= start && o.SubmittedAt < end
                                && candidates.Any(c => c.Id == a.Id)
                                && (runs.Unrestricted || runIds.Contains(a.DepartmentId) || !(decides.Unrestricted || decideIds.Contains(a.DepartmentId))
                                    || r.CreatedBy == me || (person != null && r.ManagerPersonId == person))
                          select new { a.DepartmentId, v.DepartmentName, o.Status, SubmittedAt = o.SubmittedAt!.Value, o.RespondedAt, o.DeclineKind }).ToListAsync(ct);

        var departments = rows.DistinctBy(r => r.DepartmentId).Select(r => new AnalyticsRefDto(r.DepartmentId, r.DepartmentName)).OrderBy(r => r.Name).ToList();
        if (query.DepartmentId is { } department) rows = rows.Where(r => r.DepartmentId == department).ToList();
        var facts = rows.Select(r => (r.DepartmentId, Fact: new OfferFact(r.Status, r.SubmittedAt, r.RespondedAt, r.DeclineKind))).ToList();
        var all = facts.Select(f => f.Fact).ToList();
        var (reasons, hidden) = OffersReportMath.Reasons(all, min);
        var names = departments.ToDictionary(d => d.Id, d => d.Name);
        return new OffersReportDto(from, to, min, OffersReportMath.Row(all, min),
            facts.GroupBy(f => f.DepartmentId).Select(g => new OffersReportDepartmentDto(g.Key, names[g.Key], OffersReportMath.Row(g.Select(f => f.Fact).ToList(), min)))
                .OrderByDescending(d => d.Row.Submitted).ThenBy(d => d.Name).ToList(),
            reasons, hidden, departments);
    }
}
