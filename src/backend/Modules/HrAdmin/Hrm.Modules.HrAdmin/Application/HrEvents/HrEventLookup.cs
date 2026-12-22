using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;

namespace Hrm.Modules.HrAdmin.Application;

/// <summary>Особа для форми «Нова подія»: лише те, що потрібно, щоб відрізнити однофамільців. <c>employmentId</c> — чинні трудові відносини, null — їх немає.</summary>
public sealed record HrEventPersonDto(Guid PersonId, Guid? EmploymentId, string FullName, string? DepartmentName, string? PositionName);

/// <summary>Підрозділ для форми: <c>path</c> — шлях від кореня області, щоб розрізнити однакові назви.</summary>
public sealed record HrEventDepartmentDto(Guid Id, string Name, string Path);

/// <summary>Пошук особи й підрозділу для ручної події (Q-230) у межах області <c>hradmin.hr-event.handle</c>. Себе кадровик не знаходить (Q-80).</summary>
internal sealed class HrEventLookup(HrEventAccess access, IEmployeeDirectory people, IOrgOverview overview, TimeProvider time)
{
    private const int Limit = 20;
    private const int MinQuery = 3;

    public async Task<IReadOnlyList<HrEventPersonDto>> People(string? search, CancellationToken ct)
    {
        var q = search?.Trim() ?? "";
        if (q.Length < MinQuery) return [];
        var scope = (await access.Scopes(ct)).Handle;
        if (!scope.Unrestricted && scope.DepartmentIds.Count == 0) return [];
        var today = Kyiv.Today(time);
        var hits = (await people.SearchInDepartments(q, scope.Unrestricted ? null : scope.DepartmentIds, today, Limit, ct)).Where(h => !access.IsSelf(h.PersonId)).ToList();
        var items = new List<HrEventPersonDto>(hits.Count);
        foreach (var h in hits)
        {
            var employment = h.DepartmentId is null ? null : (await people.GetEmployments(h.PersonId, ct))
                .Where(e => e.DepartmentId == h.DepartmentId && e.StartDate <= today && (e.EndDate is null || e.EndDate >= today)).OrderByDescending(e => e.StartDate).FirstOrDefault();
            items.Add(new HrEventPersonDto(h.PersonId, employment?.EmploymentId, h.FullName, h.DepartmentName, h.PositionName));
        }
        return items;
    }

    public async Task<IReadOnlyList<HrEventDepartmentDto>> Departments(CancellationToken ct)
    {
        var scope = (await access.Scopes(ct)).Handle;
        if (!scope.Unrestricted && scope.DepartmentIds.Count == 0) return [];
        var tree = await overview.GetDepartmentTree(scope.Unrestricted ? null : scope.DepartmentIds, ct);
        var byId = tree.ToDictionary(d => d.Id);
        string Path(DepartmentNode d)
        {
            var names = new List<string>();
            for (var at = d; at is not null && names.Count < 32; at = at.ParentId is { } p ? byId.GetValueOrDefault(p) : null) names.Add(at.Name);
            names.Reverse();
            return string.Join(" / ", names);
        }
        return tree.Select(d => new HrEventDepartmentDto(d.Id, d.Name, Path(d))).ToList();
    }
}
