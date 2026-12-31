using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Development.Application;

/// <summary>Показники навчання області (спільні для плитки кабінету й екрана команди): лише кількості.</summary>
internal sealed class LearningStats(DevelopmentDbContext db, IOrgOverview overview, TimeProvider time)
{
    public async Task<LearningTeamSummary> Summary(IReadOnlyCollection<Guid> departmentIds, CancellationToken ct)
    {
        var today = Kyiv.Today(time);
        var ids = departmentIds.ToList();
        var employees = ids.Count == 0 ? 0 : await overview.GetHeadcount(ids, today, ct);
        var active = db.Assignments.AsNoTracking().Where(a => ids.Contains(a.DepartmentId) && (a.Status == AssignmentStatuses.Assigned || a.Status == AssignmentStatuses.InProgress));
        var assigned = await active.CountAsync(a => a.Status == AssignmentStatuses.Assigned, ct);
        var inProgress = await active.CountAsync(a => a.Status == AssignmentStatuses.InProgress, ct);
        var overdue = await active.CountAsync(a => a.Kind == AssignmentKinds.Mandatory && a.DueOn < today, ct);
        var since = today.AddDays(-365);
        var completed = await db.Assignments.AsNoTracking().CountAsync(a => ids.Contains(a.DepartmentId) && a.Status == AssignmentStatuses.Completed && a.CompletedOn >= since, ct);
        var mandatoryActive = await active.CountAsync(a => a.Kind == AssignmentKinds.Mandatory, ct);
        var mandatoryDone = await db.Assignments.AsNoTracking().CountAsync(a => ids.Contains(a.DepartmentId) && a.Kind == AssignmentKinds.Mandatory
                                                                                && a.Status == AssignmentStatuses.Completed && a.CompletedOn >= since, ct);
        var percent = mandatoryActive + mandatoryDone == 0 ? 0 : (int)Math.Round(100.0 * mandatoryDone / (mandatoryActive + mandatoryDone));
        return new LearningTeamSummary(employees, assigned, inProgress, completed, overdue, percent);
    }

    public async Task<int> InLearning(IReadOnlyCollection<Guid> departmentIds, CancellationToken ct)
    {
        var ids = departmentIds.ToList();
        return await db.Assignments.AsNoTracking().Where(a => ids.Contains(a.DepartmentId) && (a.Status == AssignmentStatuses.Assigned || a.Status == AssignmentStatuses.InProgress))
            .Select(a => a.PersonId).Distinct().CountAsync(ct);
    }
}

internal sealed class LearningOverview(LearningStats stats) : ILearningOverview
{
    public Task<LearningTeamSummary> GetTeamSummary(IReadOnlyCollection<Guid> departmentIds, CancellationToken ct = default) => stats.Summary(departmentIds, ct);
}

/// <summary>«Моє навчання», навчання команди й картка працівника.</summary>
internal sealed class LearningViews(
    DevelopmentDbContext db, LearningAccess access, LearningPeople people, LearningStats stats, CursorProtector cursors, IOrgOverview overview, IOrgDirectory org,
    IEmployeeDirectory directory, IEmploymentFacts facts, IAccessLog accessLog, LearningPrograms programs, MandatoryTraining mandatory, CompletionReport report, Hrm.Platform.Features.IFeatureToggles toggles, TimeProvider time)
{
    private sealed record TeamCursor(string? Inner);

    public async Task<LearningMineDto> Mine(CancellationToken ct)
    {
        if (access.Employee is not { } me) return new LearningMineDto(false, null, null, [], [], [], 0, [], [], null);
        var today = Kyiv.Today(time);
        var rows = await db.Assignments.AsNoTracking().Where(a => a.PersonId == me && (a.Status == AssignmentStatuses.Assigned || a.Status == AssignmentStatuses.InProgress))
            .Join(db.Courses, a => a.CourseId, c => c.Id, (a, c) => new { a, c, Version = EF.Property<uint>(a, "xmin") }).OrderBy(x => x.a.DueOn).ThenBy(x => x.a.Id).ToListAsync(ct);
        var dtos = rows.Select(r => LearningAssignments.ToDto(r.a, r.c, today, r.Version)).ToList();
        var card = await directory.GetCard(me, ct);
        var events = await toggles.IsEnabled(DevelopmentFeatureKeys.Events, ct);
        return new LearningMineDto(true, card?.FullName, card?.PositionName,
            dtos.Where(d => d.Kind == AssignmentKinds.Mandatory).ToList(), dtos.Where(d => d.Kind == AssignmentKinds.Recommended).ToList(),
            await Completions(me, ct), dtos.Count(d => d.DisplayStatus == AssignmentDeadlines.Overdue),
            await toggles.IsEnabled(DevelopmentFeatureKeys.Rules, ct) ? await programs.Mine(me, ct) : [],
            events ? await mandatory.Mine(me, ct) : [], events ? await mandatory.NextEvent(me, ct) : null);
    }

    /// <summary>
    /// Проходження особи з оцінкою: оцінку бачать сам працівник, керівник і HRBP області та адміністратор навчання («припущення — підтвердити», Q-102),
    /// тому окремого прапорця «з оцінкою» немає. Проходження не мають підрозділу: доступ до них дає доступ до картки.
    /// </summary>
    private async Task<List<LearningCompletionDto>> Completions(Guid personId, CancellationToken ct) =>
        (await db.Completions.AsNoTracking().Where(c => c.PersonId == personId).Join(db.Courses, c => c.CourseId, k => k.Id, (c, k) => new { c, k.Title })
            .OrderByDescending(x => x.c.CompletedOn).ThenBy(x => x.c.Id).ToListAsync(ct))
        .Select(x => new LearningCompletionDto(x.c.Id, x.c.CourseId, x.Title, x.c.CompletedOn, x.c.Hours, x.c.Score, x.c.Source, x.c.LmsConfirmedAt != null)).ToList();

    /// <summary>Підрозділи для плиток і списку: вибраний (з піддеревом) чи вся область; чужий — 404.</summary>
    private async Task<List<Guid>> Departments(DepartmentScope scope, Guid? departmentId, CancellationToken ct)
    {
        if (departmentId is { } d)
        {
            if (!scope.Allows(d)) throw new NotFoundException("department_not_found", "Підрозділ не знайдено.");
            return (await org.GetSubtree(d, ct)).Where(scope.Allows).ToList();
        }
        if (scope.Unrestricted) return (await overview.GetDepartmentTree(null, ct)).Select(n => n.Id).ToList();
        return scope.DepartmentIds.ToList();
    }

    public async Task<LearningTeamSummaryDto> TeamSummary(Guid? departmentId, CancellationToken ct)
    {
        var scope = await access.Team(ct);
        var ids = await Departments(scope, departmentId, ct);
        var s = await stats.Summary(ids, ct);
        var inLearning = await stats.InLearning(ids, ct);
        return new LearningTeamSummaryDto(s.Employees, s.Assigned, s.InProgress, s.Completed, s.Overdue, s.Employees == 0 ? 0 : (int)Math.Round(100.0 * inLearning / s.Employees),
            s.MandatoryCompletionPercent);
    }

    /// <summary>Ефективність навчання вибраного підрозділу чи всієї області (БВ-6).</summary>
    public async Task<LearningTeamEffectivenessDto> TeamEffectiveness(Guid? departmentId, CancellationToken ct) =>
        await report.Effectiveness(await Departments(await access.Team(ct), departmentId, ct), ct);

    /// <summary>Обов'язкове навчання області (БВ-22): лише кількості й найближчі заходи.</summary>
    public async Task<LearningTeamMandatoryDto> TeamMandatory(Guid? departmentId, CancellationToken ct)
    {
        var scope = await access.Team(ct);
        if (departmentId is not null || !scope.Unrestricted) scope = new DepartmentScope(false, (await Departments(scope, departmentId, ct)).ToHashSet(), false);
        return await mandatory.Team(scope, ct);
    }

    public async Task<LearningTeamPageDto> Team(Guid? departmentId, string? status, string? q, string? cursor, CancellationToken ct)
    {
        var scope = await access.Team(ct);
        var ids = await Departments(scope, departmentId, ct);
        var today = Kyiv.Today(time);
        var since = today.AddDays(-365);
        var inner = cursors.Unprotect<TeamCursor>(cursor)?.Inner;
        var items = new List<LearningTeamRowDto>();
        string? next = null;
        // Фільтр за статусом діє після сторінки Org: добираємо сторінки (до 10), доки не наберемо сторінку результатів.
        for (var i = 0; i < 10 && items.Count < 25; i++)
        {
            var page = await overview.ListEmployees(ids, today, q, inner, 25, ct);
            var persons = page.Items.Select(e => e.PersonId).ToList();
            var assignments = await db.Assignments.AsNoTracking().Where(a => persons.Contains(a.PersonId) && ids.Contains(a.DepartmentId))
                .Select(a => new { a.PersonId, a.Kind, a.Status, a.DueOn, a.CompletedOn }).ToListAsync(ct);
            foreach (var e in page.Items)
            {
                var mine = assignments.Where(a => a.PersonId == e.PersonId).ToList();
                var row = new LearningTeamRowDto(e.PersonId, e.FullName, e.PositionName, mine.Count(a => a.Status == AssignmentStatuses.Assigned),
                    mine.Count(a => a.Status == AssignmentStatuses.InProgress), mine.Count(a => a.Status == AssignmentStatuses.Completed && a.CompletedOn >= since),
                    mine.Count(a => AssignmentDeadlines.IsOverdue(a.Kind, a.Status, a.DueOn, today)));
                if (status switch
                    {
                        "assigned" => row.Assigned > 0,
                        "in_progress" => row.InProgress > 0,
                        "completed" => row.CompletedYear > 0,
                        "overdue" => row.Overdue > 0,
                        _ => true
                    })
                    items.Add(row);
            }
            inner = page.NextCursor;
            if (inner is null) break;
        }
        next = inner is null ? null : cursors.Protect(new TeamCursor(inner));
        return new LearningTeamPageDto(items, next);
    }

    public async Task<LearningPersonDto> Person(Guid personId, CancellationToken ct)
    {
        var self = access.Employee == personId;
        DepartmentScope team = DepartmentScope.None, manage = DepartmentScope.None;
        if (!self)
        {
            team = access.Has(DevelopmentPermissionCodes.TeamRead) ? await access.Team(ct) : DepartmentScope.None;
            manage = access.Has(DevelopmentPermissionCodes.AssignmentManage) ? await access.Manage(ct) : DepartmentScope.None;
        }
        var pl = (await people.Placements([personId], ct)).GetValueOrDefault(personId);
        if (!self && (pl?.DepartmentId is not { } dept || !(team.Allows(dept) || manage.Allows(dept)))) throw LearningAccess.PersonNotFound();
        var card = await directory.GetCard(personId, ct) ?? throw LearningAccess.PersonNotFound();
        var today = Kyiv.Today(time);
        // Призначення фільтруються за їхнім підрозділом в області того, хто дивиться (TDD, «Видимість»): після переведення старий керівник не бачить
        // призначень нового підрозділу, а новий — старих. Сам працівник бачить усі свої.
        var visible = db.Assignments.AsNoTracking().Where(a => a.PersonId == personId);
        if (!self && !team.Unrestricted && !manage.Unrestricted)
        {
            var allowed = team.DepartmentIds.Union(manage.DepartmentIds).ToList();
            visible = visible.Where(a => allowed.Contains(a.DepartmentId));
        }
        var rows = await visible.Join(db.Courses, a => a.CourseId, c => c.Id, (a, c) => new { a, c, Version = EF.Property<uint>(a, "xmin") })
            .OrderByDescending(x => x.a.AssignedAt).ToListAsync(ct);
        var completions = await Completions(personId, ct);
        if (!self) await accessLog.RecordMany("learning_person", [personId], AccessActions.View, $"assignments={rows.Count};completions={completions.Count}", ct);
        var deptName = pl?.DepartmentId is { } d ? (await facts.GetDepartmentNames([d], ct)).GetValueOrDefault(d) : null;
        return new LearningPersonDto(personId, card.FullName, deptName ?? card.DepartmentName, card.PositionName,
            rows.Select(r => LearningAssignments.ToDto(r.a, r.c, today, r.Version)).ToList(), completions);
    }
}
