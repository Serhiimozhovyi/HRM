using System.Text.Json;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Domain;

namespace Hrm.Modules.HrAdmin.Application;

/// <summary>
/// Адресати кроку строку (рішення HR Admin, TDD «Каталог видів строку»): <c>hr</c> — <c>hradmin.deadline.handle</c>, <c>cnb</c> — роль C&amp;B,
/// <c>manager</c> — знімок керівника; ланцюжок бронювання — військово-обліковий стіл (<c>hradmin.military.handle</c>) і відповідальний
/// (<c>hradmin.military.escalation</c>). Адресат без жодного користувача відкидається.
/// </summary>
internal sealed class ControlRecipients(IAccessDirectory directory)
{
    public const string CnbRole = "cnb";

    public async Task<IReadOnlyDictionary<string, IReadOnlyList<Guid>>> Resolve(Deadline deadline, IReadOnlyList<string> audiences, CancellationToken ct)
    {
        var result = new Dictionary<string, IReadOnlyList<Guid>>();
        var department = deadline.DepartmentId;
        // Строк без підрозділу бачить лише область «все»: адресати за дозволом — користувачі з цією областю.
        async Task<List<Guid>> ByPermission(string permission) => Ids(department is { } dep
            ? await directory.FindUsersByPermission(permission, dep, ct)
            : await directory.FindUsersByPermissionInAllScope(permission, ct));
        foreach (var audience in audiences)
        {
            IReadOnlyList<Guid> users = audience switch
            {
                DeadlineAudiences.Manager => deadline.ManagerUserId is { } m ? [m] : [],
                DeadlineAudiences.Hr when !deadline.IsMilitary => await ByPermission(HrControlPermissionCodes.DeadlineHandle),
                DeadlineAudiences.Cnb when department is { } dep => Ids(await directory.FindUsersByRole(CnbRole, dep, ct)),
                DeadlineAudiences.MilitaryTask or DeadlineAudiences.MilitaryRepeat when deadline.IsMilitary => await ByPermission(HrControlPermissionCodes.MilitaryHandle),
                DeadlineAudiences.MilitaryLead when deadline.IsMilitary => await ByPermission(HrControlPermissionCodes.MilitaryEscalation),
                DeadlineAudiences.MilitaryExpired when deadline.IsMilitary =>
                    (await ByPermission(HrControlPermissionCodes.MilitaryHandle)).Union(await ByPermission(HrControlPermissionCodes.MilitaryEscalation)).ToList(),
                _ => []
            };
            if (users.Count > 0) result[audience] = users;
        }
        return result;
    }

    public static string ToJson(IReadOnlyDictionary<string, IReadOnlyList<Guid>> recipients) => JsonSerializer.Serialize(recipients);

    public static IReadOnlyDictionary<string, IReadOnlyList<Guid>> FromJson(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, List<Guid>>>(json)?.ToDictionary(p => p.Key, p => (IReadOnlyList<Guid>)p.Value) ?? [];

    private static List<Guid> Ids(IReadOnlyList<UserRef> users) => users.Select(u => u.UserId).Distinct().ToList();
}
