using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Domain;
using Hrm.Modules.HrAdmin.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.HrAdmin.Application;

/// <summary>Стан тоглів зрізу на запит.</summary>
internal sealed record ControlFeatures(bool Deadlines, bool DataCheck, bool Military, bool MilitarySync, bool ManagerNotice);

/// <summary>Області користувача за дозволами зрізу (рахуються один раз на запит API).</summary>
internal sealed record ControlScopes(
    Guid Me, DepartmentScope DeadlineHandle, DepartmentScope DeadlineNotice, DepartmentScope DataHandle, DepartmentScope DataPay, DepartmentScope DataRun,
    DepartmentScope MilitaryRead, DepartmentScope MilitaryHandle, DepartmentScope MilitaryImport, ControlFeatures Features)
{
    public DepartmentScope Of(string permission) => permission switch
    {
        HrControlPermissionCodes.DeadlineHandle => DeadlineHandle,
        HrControlPermissionCodes.DeadlineNotice => DeadlineNotice,
        HrControlPermissionCodes.DataCheckHandle => DataHandle,
        HrControlPermissionCodes.DataCheckPay => DataPay,
        HrControlPermissionCodes.DataCheckRun => DataRun,
        HrControlPermissionCodes.MilitaryRead => MilitaryRead,
        HrControlPermissionCodes.MilitaryHandle => MilitaryHandle,
        HrControlPermissionCodes.MilitaryImport => MilitaryImport,
        _ => DepartmentScope.None
    };

    public bool FeatureOf(ControlTask t) => t.Area switch
    {
        ControlAreas.Deadline => Features.Deadlines,
        ControlAreas.Military => Features.Military,
        _ => t.Permission == HrControlPermissionCodes.MilitaryHandle ? Features.Military : Features.DataCheck
    };

    /// <summary>Чи має користувач дозвіл задачі в області її підрозділу (без підрозділу — лише область «все»).</summary>
    public bool CanSee(ControlTask t) => FeatureOf(t) && (t.DepartmentId is { } d ? Of(t.Permission).Allows(d) : Of(t.Permission).Unrestricted);
}

/// <summary>
/// Видимість задач і записів військового обліку: фільтрація в SQL за дозволом і областю, чужий об'єкт — 404 (не відрізняється від неіснуючого).
/// Задача без підрозділу видима лише з областю «все».
/// </summary>
internal sealed class ControlAccess(HrAdminDbContext db, IDataScope scope, ICurrentUser user, IFeatureToggles toggles)
{
    private Task<ControlScopes>? _scopes;

    public Guid Me => user.UserId ?? throw new ForbiddenException();

    public static NotFoundException TaskNotFound() => new("task_not_found", "Задачу не знайдено.");
    public static NotFoundException RecordNotFound() => new("military_record_not_found", "Запис не знайдено.");
    public static NotFoundException DeadlineNotFound() => new("deadline_not_found", "Строк не знайдено.");

    public Task<ControlScopes> Scopes(CancellationToken ct) => _scopes ??= Load(ct);

    private async Task<ControlScopes> Load(CancellationToken ct)
    {
        var me = Me;
        async Task<DepartmentScope> Of(string permission) => user.Has(permission) ? await scope.DepartmentIds(permission, ct) : DepartmentScope.None;
        var features = new ControlFeatures(
            await toggles.IsEnabled(HrControlFeatureKeys.Deadlines, ct), await toggles.IsEnabled(HrControlFeatureKeys.DataCheck, ct),
            await toggles.IsEnabled(HrControlFeatureKeys.Military, ct), await toggles.IsEnabled(HrControlFeatureKeys.MilitarySync, ct),
            await toggles.IsEnabled(HrControlFeatureKeys.MilitaryManagerNotice, ct));
        return new ControlScopes(me, await Of(HrControlPermissionCodes.DeadlineHandle), await Of(HrControlPermissionCodes.DeadlineNotice),
            await Of(HrControlPermissionCodes.DataCheckHandle), await Of(HrControlPermissionCodes.DataCheckPay), await Of(HrControlPermissionCodes.DataCheckRun),
            await Of(HrControlPermissionCodes.MilitaryRead), await Of(HrControlPermissionCodes.MilitaryHandle), await Of(HrControlPermissionCodes.MilitaryImport), features);
    }

    /// <summary>Задачі «Строки і контроль даних»: строки (<c>deadline.handle</c>) і помилки даних (<c>data-check.handle</c>/<c>pay</c>), без військових.</summary>
    public IQueryable<ControlTask> HrTasks(ControlScopes s)
    {
        var deadlines = s.Features.Deadlines;
        var data = s.Features.DataCheck;
        var dAll = s.DeadlineHandle.Unrestricted; var dIds = s.DeadlineHandle.DepartmentIds.ToList();
        var hAll = s.DataHandle.Unrestricted; var hIds = s.DataHandle.DepartmentIds.ToList();
        var pAll = s.DataPay.Unrestricted; var pIds = s.DataPay.DepartmentIds.ToList();
        return db.ControlTasks.Where(t =>
            (deadlines && t.Area == ControlAreas.Deadline && t.Permission == HrControlPermissionCodes.DeadlineHandle
                && (dAll || (t.DepartmentId != null && dIds.Contains(t.DepartmentId.Value))))
            || (data && t.Area == ControlAreas.Data && t.Permission == HrControlPermissionCodes.DataCheckHandle
                && (hAll || (t.DepartmentId != null && hIds.Contains(t.DepartmentId.Value))))
            || (data && t.Area == ControlAreas.Data && t.Permission == HrControlPermissionCodes.DataCheckPay
                && (pAll || (t.DepartmentId != null && pIds.Contains(t.DepartmentId.Value)))));
    }

    /// <summary>Задачі військового обліку (<c>hradmin.military.handle</c> в області підрозділу).</summary>
    public IQueryable<ControlTask> MilitaryTasks(ControlScopes s)
    {
        var on = s.Features.Military;
        var all = s.MilitaryHandle.Unrestricted;
        var ids = s.MilitaryHandle.DepartmentIds.ToList();
        return db.ControlTasks.Where(t => on && t.Permission == HrControlPermissionCodes.MilitaryHandle && (all || (t.DepartmentId != null && ids.Contains(t.DepartmentId.Value))));
    }

    public IQueryable<MilitaryRecord> Records(ControlScopes s)
    {
        var all = s.MilitaryRead.Unrestricted;
        var ids = s.MilitaryRead.DepartmentIds.ToList();
        return db.MilitaryRecords.Where(r => all || (r.DepartmentId != null && ids.Contains(r.DepartmentId.Value)));
    }

    public IQueryable<Deadline> Deadlines(ControlScopes s)
    {
        var all = s.DeadlineHandle.Unrestricted;
        var ids = s.DeadlineHandle.DepartmentIds.ToList();
        return db.Deadlines.Where(d => d.Area == DeadlineAreas.Employment && s.Features.Deadlines && (all || (d.DepartmentId != null && ids.Contains(d.DepartmentId.Value))));
    }
}
