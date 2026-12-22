using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Domain;
using Hrm.Modules.HrAdmin.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Security;

namespace Hrm.Modules.HrAdmin.Application;

internal sealed record HrEventScopes(Guid Me, DepartmentScope Read, DepartmentScope Handle);

/// <summary>
/// Видимість кадрових подій: подія видна в області поточного підрозділу й (переведення) цільового. Фільтр — у SQL; чужа чи неіснуюча подія — однаковий
/// 404 <c>hr_event_not_found</c>.
/// </summary>
internal sealed class HrEventAccess(HrAdminDbContext db, IDataScope scope, ICurrentUser user)
{
    private Task<HrEventScopes>? _scopes;

    public Guid Me => user.UserId ?? throw new ForbiddenException();

    public static NotFoundException NotFound() => new("hr_event_not_found", "Кадрову подію не знайдено.");

    public Task<HrEventScopes> Scopes(CancellationToken ct) => _scopes ??= Load(ct);

    private async Task<HrEventScopes> Load(CancellationToken ct)
    {
        var me = Me;
        async Task<DepartmentScope> Of(string permission) => user.Has(permission) ? await scope.DepartmentIds(permission, ct) : DepartmentScope.None;
        return new HrEventScopes(me, await Of(HrEventPermissionCodes.Read), await Of(HrEventPermissionCodes.Handle));
    }

    /// <summary>Область <c>hradmin.hr-event.pay</c> (новий оклад у пакеті для 1С); без дозволу — порожня.</summary>
    public async Task<DepartmentScope> PayScope(CancellationToken ct) =>
        user.Has(HrEventPermissionCodes.Pay) ? await scope.DepartmentIds(HrEventPermissionCodes.Pay, ct) : DepartmentScope.None;

    public IQueryable<HrEvent> Visible(DepartmentScope s)
    {
        // Подію про себе кадровик не бачить і не веде, як і запит про себе (Q-80).
        var self = user.EmployeeId;
        var events = self is { } person ? db.HrEvents.Where(e => e.PersonId != person) : db.HrEvents;
        if (s.Unrestricted) return events;
        var ids = s.DepartmentIds.ToList();
        return events.Where(e => ids.Contains(e.DepartmentId) || (e.TargetDepartmentId != null && ids.Contains(e.TargetDepartmentId.Value)));
    }

    /// <summary>Подія про самого користувача (його обліковий запис прив'язано до цієї особи).</summary>
    public bool IsSelf(Guid? personId) => personId is { } p && user.EmployeeId == p;

    public static bool Allows(DepartmentScope s, HrEvent e) =>
        s.Allows(e.DepartmentId) || (e.TargetDepartmentId is { } target && s.Allows(target));
}

/// <summary>Шифрування приміток і причин події (SDR-0001): контекст прив'язує шифр до події, поля й кроку.</summary>
internal sealed class HrEventCrypto(IFieldProtector protector)
{
    public static string Context(Guid eventId, string field) => $"hradmin.hr_event:{eventId}:{field}";
    public static string StepContext(Guid eventId, string step, string field) => $"hradmin.hr_event:{eventId}:step:{step}:{field}";

    public string Protect(string context, string? text) => string.IsNullOrWhiteSpace(text) ? "" : protector.Protect(text.Trim(), context);

    public string Unprotect(string context, string cipher) => string.IsNullOrEmpty(cipher) ? "" : protector.Unprotect(cipher, context);
}
