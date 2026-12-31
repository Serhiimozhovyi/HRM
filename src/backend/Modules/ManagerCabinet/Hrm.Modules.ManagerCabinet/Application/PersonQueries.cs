using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;

namespace Hrm.Modules.ManagerCabinet.Application;

public sealed record GetPersonQuery(Guid PersonId) : IQuery<PersonCardDto>;

/// <summary>
/// Картка працівника (БВ-6). Нового доступу не дає: особу видно лише за чинними трудовими відносинами в області <c>manager.team.read</c>, а кожен
/// блок має ту саму область і дозвіл, що й відповідна сторінка кабінету. Чужа чи неіснуюча особа — 404. Кожен перегляд — рядок у журналі доступу.
/// </summary>
internal sealed class GetPersonHandler(
    CabinetAreaResolver resolver, CabinetSections sections, IOrgOverview org, IEmployeeDirectory directory, IAbsenceOverview absences,
    IAccessLog accessLog, ISettings settings, TimeProvider time) : IQueryHandler<GetPersonQuery, PersonCardDto>
{
    public const string AccessEntityType = "ManagerPerson";
    private const int AbsencePastDays = 270;
    private const int AbsenceAheadDays = 90;

    public async Task<PersonCardDto> Handle(GetPersonQuery query, CancellationToken ct)
    {
        var today = KyivTime.Today(time);
        var area = await resolver.Resolve(null, ct);
        var team = await resolver.Source(area, ManagerCabinetModule.TeamRead, ct);
        var row = team.Ids.Count == 0 ? null : await org.GetEmployee(query.PersonId, team.Ids, today, ct);
        if (row is null) throw new NotFoundException("person_not_found", "Працівника не знайдено.");
        await accessLog.Record(AccessEntityType, row.PersonId, "view", ct);

        // Шлях підрозділу й керівник — лише в межах області.
        var byId = area.Tree.Where(d => team.Ids.Contains(d.Id)).ToDictionary(d => d.Id);
        var path = new List<DepartmentNode>();
        for (var node = byId.GetValueOrDefault(row.DepartmentId); node is not null && path.Count < 50;
             node = node.ParentId is { } parent ? byId.GetValueOrDefault(parent) : null)
            path.Add(node);
        // Керівник підрозділу сам собі не керівник: шукаємо вище.
        var head = path.Select(d => d.HeadName).FirstOrDefault(name => name is not null && name != row.FullName);

        var placements = (await directory.GetEmployments(row.PersonId, ct)).Where(e => team.Ids.Contains(e.DepartmentId) && e.StartDate <= today)
            .Select(e => new PersonPlacementDto(e.DepartmentName, e.PositionName, e.StartDate, e.EndDate)).ToList();

        var newcomer = (await sections.Newcomers(area, false, ct))?.FirstOrDefault(c => c.PersonId == row.PersonId);
        var exit = (await sections.UpcomingExits(area, today, today.AddYears(1), ct)).FirstOrDefault(e => e.PersonId == row.PersonId);
        var deadlines = (await org.ListEmploymentDeadlines([row.DepartmentId], today, today.AddDays(366), ct))
            // Дата зі справи адаптації перекриває випробувальний термін з Org, як у «Найближчих строках».
            .Where(d => d.PersonId == row.PersonId && !(d.Kind == EmploymentDeadlineKind.ProbationEnd && newcomer?.ProbationEndDate is not null))
            .Select(d => new DeadlineDto(d.Kind == EmploymentDeadlineKind.ProbationEnd ? DeadlineKinds.ProbationEnd : DeadlineKinds.ContractEnd,
                d.PersonId, d.FullName, d.DepartmentName, d.PositionName, d.Date)).ToList();
        if (newcomer?.ProbationEndDate is { } probation && probation >= today)
            deadlines.Add(new DeadlineDto(DeadlineKinds.ProbationEnd, row.PersonId, row.FullName, row.DepartmentName, row.PositionName, probation));
        if (exit is not null)
            deadlines.Add(new DeadlineDto(DeadlineKinds.LastWorkingDay, row.PersonId, row.FullName, row.DepartmentName, row.PositionName, exit.LastDay));

        var structure = await org.GetDataFreshness([row.DepartmentId], OrgDataset.Structure, ct);
        var (absenceBlock, absenceFreshness) = await Absences(area, row, today, ct);
        var marks = await sections.AbsenceMarks(area, [row], today, ct);
        return new PersonCardDto(row.PersonId, row.FullName, row.DepartmentId, path.AsEnumerable().Reverse().Select(d => d.Name).ToList(), row.PositionName, head,
            row.StartDate, row.CompanyStartDate, CabinetMetrics.Years(row.CompanyStartDate, today), CabinetMetrics.Years(row.StartDate, today),
            marks.GetValueOrDefault(row.PersonId), placements, deadlines.OrderBy(d => d.Date).ToList(), absenceBlock, newcomer?.CaseId, exit?.CaseId,
            new DataFreshnessDto(new FreshnessDto(structure.ImportedAt), absenceFreshness));
    }

    /// <summary>Відсутності: лише з <c>manager.absence.read</c> у підрозділі особи й за наявного імпорту; інакше <c>null</c>, а не «відсутностей немає».</summary>
    private async Task<(PersonAbsencesDto? Block, AbsenceFreshnessDto? Freshness)> Absences(CabinetArea area, EmployeeRow row, DateOnly today, CancellationToken ct)
    {
        if (!await sections.AbsencesAvailable(ct)) return (null, null);
        var source = await resolver.Source(area, CabinetSections.AbsencePermission, ct);
        if (!source.Ids.Contains(row.DepartmentId)) return (null, null);
        var (freshness, covered) = await sections.AbsenceFreshness([row.DepartmentId], ct);
        if (covered.Count == 0) return (null, freshness);
        var (from, to) = (today.AddDays(-AbsencePastDays), today.AddDays(AbsenceAheadDays));
        var calendar = await absences.ListAbsences(covered, from, to, 1, ct, row.PersonId);
        var found = calendar.Rows.SingleOrDefault();
        var warnDays = await AbsenceConfig.BalanceWarnDays(settings, ct);
        return (new PersonAbsencesDto(from, to,
            (found?.Intervals ?? []).OrderByDescending(i => i.Start).Select(i => new AbsenceIntervalDto(i.Kind, i.Start, i.End, i.Planned)).ToList(),
            found?.AnnualDaysLeft, found?.AnnualDaysLeft is null ? null : calendar.BalanceAsOf, found?.AnnualDaysLeft >= warnDays), freshness);
    }
}
