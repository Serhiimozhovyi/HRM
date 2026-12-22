using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Org.Domain;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Org.Infrastructure;

/// <summary>
/// Факти Org для HR Admin (строки, нічна перевірка даних). Прав не перевіряє. Окладів і сум не віддає: лише <c>HasSalary</c>.
/// Фільтри — у SQL, до проєкції в позиційні записи.
/// </summary>
internal sealed class EmploymentFacts(OrgDbContext db, TimeProvider time) : IEmploymentFacts
{
    public const int MaxPersonsPerPage = 1000;

    private sealed record Ref(Guid EmploymentId, Guid PersonId, Guid DepartmentId, Guid? ManagerPersonId, Guid? HeadPersonId);

    public async Task<IReadOnlyList<TermEnd>> ListTermEnds(DateOnly rangeFrom, DateOnly to, DateOnly activeOn, CancellationToken ct = default)
    {
        var result = new List<TermEnd>();

        var employments = await (
            from e in db.Employments.AsNoTracking()
            join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
            join d in db.Departments on s.DepartmentId equals d.Id
            where e.StartDate <= activeOn && (e.EndDate == null || e.EndDate >= activeOn)
                  && ((e.ContractEndDate >= rangeFrom && e.ContractEndDate <= to) || (e.ProbationEndDate >= rangeFrom && e.ProbationEndDate <= to))
            select new { e.Id, e.PersonId, DepartmentId = s.DepartmentId, e.ManagerPersonId, Head = d.HeadPersonId, e.ContractEndDate, e.ProbationEndDate }).ToListAsync(ct);
        foreach (var e in employments)
        {
            if (e.ContractEndDate is { } contract && contract >= rangeFrom && contract <= to)
                result.Add(new TermEnd($"org.employment:{e.Id}:contract_end", TermEndKinds.ContractEnd, contract, e.PersonId, e.Id, e.DepartmentId, e.ManagerPersonId, e.Head));
            if (e.ProbationEndDate is { } probation && probation >= rangeFrom && probation <= to)
                result.Add(new TermEnd($"org.employment:{e.Id}:probation_end", TermEndKinds.ProbationEnd, probation, e.PersonId, e.Id, e.DepartmentId, e.ManagerPersonId, e.Head));
        }

        var terms = await (
            from t in db.EmploymentTerms.AsNoTracking()
            join e in db.Employments on t.EmploymentId equals e.Id
            join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
            join d in db.Departments on s.DepartmentId equals d.Id
            where t.EndDate >= rangeFrom && t.EndDate <= to && e.StartDate <= activeOn && (e.EndDate == null || e.EndDate >= activeOn)
            select new { t.Id, t.Kind, t.EndDate, t.PersonId, EmploymentId = e.Id, DepartmentId = s.DepartmentId, e.ManagerPersonId, Head = d.HeadPersonId }).ToListAsync(ct);
        foreach (var t in terms)
        {
            var kind = t.Kind switch
            {
                EmploymentTermKinds.TemporaryAllowance => TermEndKinds.TemporaryAllowanceEnd,
                EmploymentTermKinds.Combination => TermEndKinds.CombinationEnd,
                EmploymentTermKinds.Acting => TermEndKinds.ActingEnd,
                EmploymentTermKinds.TemporaryTransfer => TermEndKinds.TemporaryTransferEnd,
                _ => null
            };
            if (kind is not null)
                result.Add(new TermEnd($"org.employment_term:{t.Id}", kind, t.EndDate, t.PersonId, t.EmploymentId, t.DepartmentId, t.ManagerPersonId, t.Head));
        }

        result.AddRange(await MaternityEnds(rangeFrom, to, activeOn, ct));
        return result.OrderBy(x => x.DueOn).ThenBy(x => x.SourceRef, StringComparer.Ordinal).ToList();
    }

    private sealed record MaternityRow(Guid AbsenceId, Guid PersonId, Guid EmploymentId, DateOnly Start, DateOnly End);

    /// <summary>Ланцюжки підтверджених декретних відсутностей без перерви (наступна починається не пізніше ніж наступного дня): остання дата.</summary>
    private async Task<List<MaternityRow>> MaternityChains(DateOnly endsFrom, CancellationToken ct)
    {
        var persons = await db.Absences.AsNoTracking()
            .Where(a => !a.Planned && a.Kind == AbsenceKinds.MaternityLeave && a.EndDate >= endsFrom.AddDays(-1)).Select(a => a.PersonId).Distinct().ToListAsync(ct);
        if (persons.Count == 0) return [];
        var all = await db.Absences.AsNoTracking()
            .Where(a => !a.Planned && a.Kind == AbsenceKinds.MaternityLeave && persons.Contains(a.PersonId))
            .Select(a => new MaternityRow(a.Id, a.PersonId, a.EmploymentId, a.StartDate, a.EndDate)).ToListAsync(ct);
        var chains = new List<MaternityRow>();
        foreach (var group in all.GroupBy(a => a.PersonId))
        {
            MaternityRow? first = null, last = null;
            var end = DateOnly.MinValue;
            foreach (var a in group.OrderBy(a => a.Start).ThenBy(a => a.AbsenceId))
            {
                if (first is not null && a.Start <= end.AddDays(1))
                {
                    if (a.End > end) { end = a.End; last = a; }
                    continue;
                }
                if (first is not null) chains.Add(new MaternityRow(first.AbsenceId, first.PersonId, last!.EmploymentId, first.Start, end));
                first = a;
                last = a;
                end = a.End;
            }
            if (first is not null) chains.Add(new MaternityRow(first.AbsenceId, first.PersonId, last!.EmploymentId, first.Start, end));
        }
        return chains;
    }

    private async Task<List<TermEnd>> MaternityEnds(DateOnly rangeFrom, DateOnly to, DateOnly activeOn, CancellationToken ct)
    {
        var chains = (await MaternityChains(rangeFrom, ct)).Where(c => c.End >= rangeFrom && c.End <= to).ToList();
        if (chains.Count == 0) return [];
        var ids = chains.Select(c => c.EmploymentId).Distinct().ToList();
        var refs = await (
            from e in db.Employments.AsNoTracking()
            join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
            join d in db.Departments on s.DepartmentId equals d.Id
            where ids.Contains(e.Id) && e.StartDate <= activeOn && (e.EndDate == null || e.EndDate >= activeOn)
            select new Ref(e.Id, e.PersonId, s.DepartmentId, e.ManagerPersonId, d.HeadPersonId)).ToListAsync(ct);
        var byEmployment = refs.ToDictionary(r => r.EmploymentId);
        return chains.Where(c => byEmployment.ContainsKey(c.EmploymentId)).Select(c =>
        {
            var r = byEmployment[c.EmploymentId];
            return new TermEnd($"org.absence:{c.AbsenceId}", TermEndKinds.MaternityLeaveEnd, c.End, c.PersonId, c.EmploymentId, r.DepartmentId, r.ManagerPersonId, r.HeadPersonId);
        }).ToList();
    }

    public async Task<EmploymentFactPage> ListEmploymentFacts(Guid? afterPersonId, int take, CancellationToken ct = default)
    {
        take = Math.Clamp(take, 1, MaxPersonsPerPage);
        var persons = db.Employments.AsNoTracking().Select(e => e.PersonId);
        if (afterPersonId is { } after) persons = persons.Where(p => p.CompareTo(after) > 0);
        var ids = await persons.Distinct().OrderBy(p => p).Take(take).ToListAsync(ct);
        if (ids.Count == 0) return new EmploymentFactPage([], null);

        var rows = await (
            from e in db.Employments.AsNoTracking()
            join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
            join d in db.Departments on s.DepartmentId equals d.Id
            where ids.Contains(e.PersonId)
            select new
            {
                e.Id, e.PersonId, DepartmentId = s.DepartmentId, e.Fte, e.StartDate, e.EndDate, e.ManagerPersonId, Head = d.HeadPersonId, e.Source,
                HasSalary = e.Salary != null || s.Salary != null
            }).ToListAsync(ct);

        // Чи активний керівник: у нього є трудові відносини, активні сьогодні (за Києвом).
        var managerIds = rows.Where(r => r.ManagerPersonId != null).Select(r => r.ManagerPersonId!.Value).Distinct().ToList();
        var today = Application.Absences.Kyiv.Today(time);
        var activeManagers = managerIds.Count == 0 ? new HashSet<Guid>()
            : (await db.Employments.AsNoTracking().Where(e => managerIds.Contains(e.PersonId) && e.StartDate <= today && (e.EndDate == null || e.EndDate >= today))
                .Select(e => e.PersonId).Distinct().ToListAsync(ct)).ToHashSet();

        var items = rows.Select(r => new EmploymentFact(r.Id, r.PersonId, r.DepartmentId, r.Fte, r.StartDate, r.EndDate, r.ManagerPersonId,
            r.ManagerPersonId is { } m && activeManagers.Contains(m), r.Head == r.PersonId, r.HasSalary, r.Source)).ToList();
        return new EmploymentFactPage(items, ids.Count == take ? ids[^1] : null);
    }

    public async Task<IReadOnlyList<ActiveEmployment>> ListActiveEmployments(
        IReadOnlyCollection<Guid> departmentIds, IReadOnlyCollection<Guid>? positionIds, Guid? afterEmploymentId, int take, CancellationToken ct = default)
    {
        var depts = departmentIds.Distinct().ToList();
        if (depts.Count == 0) return [];
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);
        var positions = positionIds?.Distinct().ToList();
        var query =
            from e in db.Employments.AsNoTracking()
            join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
            where e.StartDate <= today && (e.EndDate == null || e.EndDate >= today) && depts.Contains(s.DepartmentId)
                  // Лише основне місце особи: немає активних відносин з пізнішим початком.
                  && !db.Employments.Any(o => o.PersonId == e.PersonId && o.Id != e.Id && o.StartDate <= today && (o.EndDate == null || o.EndDate >= today)
                                              && (o.StartDate > e.StartDate || (o.StartDate == e.StartDate && o.Id.CompareTo(e.Id) < 0)))
            select new { e.Id, e.PersonId, s.DepartmentId, s.PositionId };
        if (positions is { Count: > 0 }) query = query.Where(x => positions.Contains(x.PositionId));
        if (afterEmploymentId is { } after) query = query.Where(x => x.Id.CompareTo(after) > 0);
        var rows = await query.OrderBy(x => x.Id).Take(Math.Clamp(take, 1, 1000)).ToListAsync(ct);
        return rows.Select(x => new ActiveEmployment(x.Id, x.PersonId, x.DepartmentId, x.PositionId)).ToList();
    }

    public Task<IReadOnlyList<PersonPlacement>> GetPlacements(IReadOnlyCollection<Guid> personIds, DateOnly today, CancellationToken ct = default) =>
        Placements(personIds, today, mainFirst: false, ct);

    public Task<IReadOnlyList<PersonPlacement>> GetMainPlacements(IReadOnlyCollection<Guid> personIds, DateOnly today, CancellationToken ct = default) =>
        Placements(personIds, today, mainFirst: true, ct);

    private async Task<IReadOnlyList<PersonPlacement>> Placements(IReadOnlyCollection<Guid> personIds, DateOnly today, bool mainFirst, CancellationToken ct)
    {
        var ids = personIds.Distinct().ToList();
        if (ids.Count == 0) return [];
        var rows = await (
            from e in db.Employments.AsNoTracking()
            join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
            join d in db.Departments on s.DepartmentId equals d.Id
            where ids.Contains(e.PersonId)
            select new { e.PersonId, EmploymentId = e.Id, e.EmploymentType, e.StartDate, e.EndDate, DepartmentId = s.DepartmentId, s.PositionId, e.ManagerPersonId, Head = d.HeadPersonId })
            .ToListAsync(ct);
        return ids.Select(id =>
        {
            var mine = rows.Where(r => r.PersonId == id).ToList();
            var active = mine.Where(r => r.StartDate <= today && (r.EndDate == null || r.EndDate >= today)).OrderByDescending(r => r.StartDate).ThenBy(r => r.EmploymentId).ToList();
            var lastEnd = mine.Where(r => r.EndDate != null).Select(r => r.EndDate).DefaultIfEmpty().Max();
            if (active.Count > 0)
            {
                // GetMainPlacements — правило MainPlacement (тригери розвитку), GetPlacements — найпізніший початок.
                var main = mainFirst
                    ? active.First(r => r.EmploymentId == MainPlacementRules.Pick(active.Select(a => new PlacementCandidate(a.EmploymentId, a.EmploymentType, a.StartDate)))!.EmploymentId)
                    : active[0];
                return new PersonPlacement(id, true, main.EmploymentId, main.DepartmentId, main.ManagerPersonId, main.Head, lastEnd, active.Min(r => r.StartDate))
                {
                    ActiveEmploymentIds = active.Select(r => r.EmploymentId).ToList(),
                    PositionId = main.PositionId
                };
            }
            // Не працює: останнє місце (за найпізнішим початком) лишається для маршруту й області.
            var latest = mine.OrderByDescending(r => r.StartDate).ThenBy(r => r.EmploymentId).FirstOrDefault();
            return new PersonPlacement(id, false, latest?.EmploymentId, latest?.DepartmentId, latest?.ManagerPersonId, latest?.Head, lastEnd, null) { PositionId = latest?.PositionId };
        }).ToList();
    }

    public async Task<MainPlacementPage> ListMainPlacements(Guid? afterPersonId, int take, DateOnly today, CancellationToken ct = default)
    {
        take = Math.Clamp(take, 1, MaxPersonsPerPage);
        var active = db.Employments.AsNoTracking().Where(e => e.StartDate <= today && (e.EndDate == null || e.EndDate >= today));
        var persons = active.Select(e => e.PersonId);
        if (afterPersonId is { } after) persons = persons.Where(p => p.CompareTo(after) > 0);
        // Порядок і межі сторінки — з PostgreSQL (uuid): той самий порядок бачить видалення знімка під keyset у Development.
        var ids = await persons.Distinct().OrderBy(p => p).Take(take).ToListAsync(ct);
        if (ids.Count == 0) return new MainPlacementPage([], [], null);
        var rows = await (
            from e in active
            join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
            join d in db.Departments on s.DepartmentId equals d.Id
            join p in db.Positions on s.PositionId equals p.Id
            where ids.Contains(e.PersonId)
            select new { e.Id, e.PersonId, e.EmploymentType, e.StartDate, s.DepartmentId, s.PositionId, p.Category, Head = d.HeadPersonId }).ToListAsync(ct);
        var byPerson = rows.GroupBy(r => r.PersonId).ToDictionary(g => g.Key, g => g.ToList());
        var result = new List<MainPlacement>(ids.Count);
        var skipped = new List<Guid>();
        foreach (var id in ids)
        {
            // Відносини закінчились чи змінились між двома запитами: особу пропускаємо, але курсор і межі сторінки — за вибраними id.
            if (!byPerson.TryGetValue(id, out var mine))
            {
                skipped.Add(id);
                continue;
            }
            var pick = MainPlacementRules.Pick(mine.Select(r => new PlacementCandidate(r.Id, r.EmploymentType, r.StartDate)))!;
            var r = mine.First(x => x.Id == pick.EmploymentId);
            result.Add(new MainPlacement(id, r.Id, r.DepartmentId, r.PositionId, r.Category, r.Head == id, r.StartDate));
        }
        return new MainPlacementPage(result, skipped, ids[^1]);
    }

    public async Task<IReadOnlyList<NewHire>> ListNewHires(DateOnly rangeFrom, DateOnly to, CancellationToken ct = default) =>
        await (
            from e in db.Employments.AsNoTracking()
            join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
            where e.StartDate >= rangeFrom && e.StartDate <= to
                  && !db.Employments.Any(o => o.PersonId == e.PersonId && o.Id != e.Id && o.StartDate < e.StartDate && (o.EndDate == null || o.EndDate >= e.StartDate.AddDays(-1)))
            select new NewHire(e.Id, e.PersonId, s.DepartmentId, e.StartDate)).ToListAsync(ct);

    public async Task<IReadOnlyList<AbsenceAfterEnd>> ListAbsencesAfterEnd(CancellationToken ct = default) =>
        await (
            from a in db.Absences.AsNoTracking()
            join e in db.Employments on a.EmploymentId equals e.Id
            join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
            where !a.Planned && e.EndDate != null && a.StartDate > e.EndDate
            select new AbsenceAfterEnd(a.Id, e.Id, e.PersonId, s.DepartmentId)).ToListAsync(ct);

    public async Task<IReadOnlyList<MaternityReturn>> ListMaternityReturns(DateOnly rangeFrom, DateOnly to, CancellationToken ct = default)
    {
        var chains = (await MaternityChains(rangeFrom, ct)).Where(c => c.End >= rangeFrom && c.End <= to).ToList();
        if (chains.Count == 0) return [];
        var persons = chains.Select(c => c.PersonId).Distinct().ToList();
        // Особа активна, якщо має чинні відносини в день після закінчення декрету.
        var employments = await (
            from e in db.Employments.AsNoTracking()
            join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
            where persons.Contains(e.PersonId)
            select new { e.PersonId, EmploymentId = e.Id, e.StartDate, e.EndDate, DepartmentId = s.DepartmentId }).ToListAsync(ct);
        var result = new List<MaternityReturn>();
        foreach (var c in chains)
        {
            var next = c.End.AddDays(1);
            var active = employments.Where(e => e.PersonId == c.PersonId && e.StartDate <= next && (e.EndDate == null || e.EndDate >= next)).OrderByDescending(e => e.StartDate).FirstOrDefault();
            if (active is null) continue;
            result.Add(new MaternityReturn(c.AbsenceId, c.PersonId, active.EmploymentId, active.DepartmentId, c.End));
        }
        return result;
    }

    public async Task<IReadOnlySet<Guid>> ListAbsentPersons(IReadOnlyCollection<Guid> personIds, DateOnly date, CancellationToken ct = default)
    {
        var ids = personIds.Distinct().ToList();
        if (ids.Count == 0) return new HashSet<Guid>();
        return (await db.Absences.AsNoTracking().Where(a => !a.Planned && ids.Contains(a.PersonId) && a.StartDate <= date && a.EndDate >= date)
            .Select(a => a.PersonId).Distinct().ToListAsync(ct)).ToHashSet();
    }

    public async Task<IReadOnlyList<ImportRejectionFact>> ListImportRejections(CancellationToken ct = default)
    {
        var rows = await (
            from r in db.ImportRejections.AsNoTracking()
            join u in db.StaffingUnits on new { r.Source, Ext = r.StaffingUnitExtRef } equals new { u.Source, Ext = (string?)u.ExtRef } into units
            from unit in units.DefaultIfEmpty()
            select new { r.Source, r.ExtRef, r.Sheet, r.Row, r.Code, DepartmentId = (Guid?)unit.DepartmentId }).ToListAsync(ct);
        return rows.Select(r => new ImportRejectionFact(r.Source, r.ExtRef.Length > 0 ? r.ExtRef : $"{r.Sheet}#{r.Row}", r.Sheet, r.Row, r.Code, r.DepartmentId)).ToList();
    }

    public async Task<IReadOnlyDictionary<Guid, string>> GetDepartmentNames(IReadOnlyCollection<Guid> departmentIds, CancellationToken ct = default)
    {
        var ids = departmentIds.Distinct().ToList();
        if (ids.Count == 0) return new Dictionary<Guid, string>();
        return await db.Departments.AsNoTracking().Where(d => ids.Contains(d.Id)).ToDictionaryAsync(d => d.Id, d => d.Name, ct);
    }

    public async Task<IReadOnlyList<HeldPosition>> GetHeldPositions(IReadOnlyCollection<Guid> personIds, DateOnly today, bool includeFuture, CancellationToken ct = default)
    {
        var ids = personIds.Distinct().ToList();
        if (ids.Count == 0) return [];
        var q = db.Employments.AsNoTracking().Where(e => ids.Contains(e.PersonId) && (e.EndDate == null || e.EndDate >= today));
        if (!includeFuture) q = q.Where(e => e.StartDate <= today);
        return await (
            from e in q
            join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
            select new HeldPosition(e.PersonId, e.Id, s.PositionId, s.DepartmentId, e.StartDate, e.EndDate)).ToListAsync(ct);
    }

    public async Task<IReadOnlyDictionary<Guid, string>> GetPositionNames(IReadOnlyCollection<Guid> positionIds, CancellationToken ct = default)
    {
        var ids = positionIds.Distinct().ToList();
        if (ids.Count == 0) return new Dictionary<Guid, string>();
        return await db.Positions.AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Name, ct);
    }
}
