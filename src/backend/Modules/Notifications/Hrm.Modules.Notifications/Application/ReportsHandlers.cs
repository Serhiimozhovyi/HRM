using System.Globalization;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Notifications.Contracts;
using Hrm.Modules.Notifications.Infrastructure;
using Hrm.Modules.Reports.Contracts;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Realtime;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Notifications.Application;

/// <summary>Ключ дедуплікації повідомлень алерту: <c>reports.alert:{id}</c> — одне на адресата за весь час життя алерту.</summary>
internal static class ReportsAlertKeys
{
    public static string For(Guid alertId) => $"reports.alert:{alertId}";
}

/// <summary>
/// Алерт відкрито → одне повідомлення в застосунку кожному адресату (без email). Адресати — за дозволом перегляду алерту: алерт підприємства — лише
/// область «все» чи «підприємство» (<see cref="IAccessDirectory.FindUsersByPermissionForEnterprise"/>), алерт підрозділу — область, що охоплює підрозділ.
/// У тексті немає ПІБ і сум (білий список <see cref="ReportsTemplateCodes.AllowedModelKeys"/>). Алерт уже закрито до доставки — нічого.
/// </summary>
internal sealed class HrMetricAlertOpenedHandler(
    NotificationsDbContext db, OnboardingNotifier notifier, IMetricAlertDirectory alerts, IAccessDirectory access, IFeatureToggles toggles, IRealtimePublisher realtime)
    : IIntegrationEventHandler<HrMetricAlertOpened>
{
    private static readonly CultureInfo Uk = CultureInfo.GetCultureInfo("uk-UA");

    public async Task Handle(HrMetricAlertOpened evt, CancellationToken ct)
    {
        if (await toggles.IsEnabled(ReportsFeatureKeys.Alerts, ct) && await alerts.Get(evt.AlertId, ct) is { Status: "open" } a)
        {
            var users = a.DepartmentId is { } d
                ? await access.FindUsersByPermission(a.Permission, d, ct)
                : await access.FindUsersByPermissionForEnterprise(a.Permission, a.EnterpriseId, ct);
            // Додаткові дозволи (алерт окладів — comp.salary.read) з тією самою областю: адресат — лише той, хто має всі.
            foreach (var extra in a.AlsoRequired)
            {
                var holders = (a.DepartmentId is { } dd
                    ? await access.FindUsersByPermission(extra, dd, ct)
                    : await access.FindUsersByPermissionForEnterprise(extra, a.EnterpriseId, ct)).Select(u => u.UserId).ToHashSet();
                users = users.Where(u => holders.Contains(u.UserId)).ToList();
            }
            foreach (var extra in a.AlsoRequiredForEnterprise)
            {
                var holders = (await access.FindUsersByPermissionForEnterprise(extra, a.EnterpriseId, ct)).Select(u => u.UserId).ToHashSet();
                users = users.Where(u => holders.Contains(u.UserId)).ToList();
            }
            var code = ReportsTemplateCodes.ForAlert(a.Code);
            var model = Model(a);
            ReportsTemplateCodes.EnsureModel(code, model.Keys);
            await notifier.Send(users, code, model, ReportsAlertKeys.For(a.Id), ct, email: false);
        }
        await InboxSaver.Save(db, realtime, ct);
    }

    internal static Dictionary<string, string> Model(HrMetricAlertNotice a)
    {
        var model = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["enterprise"] = a.EnterpriseName, ["month"] = a.Month.ToString("yyyy-MM", CultureInfo.InvariantCulture), ["link"] = a.Link
        };
        if (a.DepartmentName is not null) model["department"] = a.DepartmentName;
        if (a.Function is not null) model["function"] = a.Function;
        if (a.Code == HrMetricAlertCodes.BelowSalaryRange) model["count"] = ((int)a.Value).ToString(CultureInfo.InvariantCulture);
        else
        {
            model["value"] = a.Value.ToString("0.#", Uk);
            model["threshold"] = a.Threshold.ToString("0.#", Uk);
        }
        return model;
    }
}

/// <summary>
/// Алерт закрито → непрочитані повідомлення алерту прибираються (прочитані лишаються в історії); їхнім адресатам — <c>inboxChanged</c> у реальному часі
/// (лічильник непрочитаних змінився), як і при доставці.
/// </summary>
internal sealed class HrMetricAlertClosedHandler(NotificationsDbContext db, IRealtimePublisher realtime) : IIntegrationEventHandler<HrMetricAlertClosed>
{
    public async Task Handle(HrMetricAlertClosed evt, CancellationToken ct)
    {
        var key = ReportsAlertKeys.For(evt.AlertId);
        db.InboxItems.RemoveRange(await db.InboxItems.Where(i => i.DedupeKey == key && i.ReadAt == null).ToListAsync(ct));
        await InboxSaver.Save(db, realtime, ct);
    }
}
