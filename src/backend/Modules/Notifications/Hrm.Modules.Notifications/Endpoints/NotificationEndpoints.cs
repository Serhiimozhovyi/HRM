using Hrm.Modules.Notifications.Application;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;

namespace Hrm.Modules.Notifications.Endpoints;

internal static class NotificationEndpoints
{
    public static void Map(IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/notifications").WithTags("Notifications");

        g.MapGet("", (IDispatcher d, CancellationToken ct) => d.Query(new ListNotificationsQuery(), ct))
            .WithName("listNotifications")
            .RequirePermission(NotificationsPermissions.Read);

        g.MapPost("/{id:guid}/read", async (Guid id, IDispatcher d, CancellationToken ct) =>
            {
                await d.Send(new MarkReadCommand(id), ct);
                return TypedResults.NoContent();
            })
            .WithName("markNotificationRead")
            .RequirePermission(NotificationsPermissions.Read);

        // Telegram (ADR-0042). Стан і відключення свого чату працюють і з вимкненим тоглом: відмовитися можна будь-коли.
        var telegram = g.MapGroup("/telegram");
        telegram.MapGet("/me", (TelegramLinks links, CancellationToken ct) => links.Mine(ct))
            .WithName("getMyTelegram")
            .WithDescription("Мій Telegram: чи працює канал, чи підключено чат. Id чату не повертається.")
            .RequirePermission(NotificationsPermissions.Read);
        telegram.MapPost("/me/code", (TelegramConsentRequest body, TelegramLinks links, CancellationToken ct) => links.IssueMine(body, ct))
            .WithName("issueMyTelegramCode")
            .WithDescription("Одноразовий код прив'язки (15 хвилин; показується один раз, попередній скасовується). Коди: 404 feature_disabled, 422 telegram_consent_required.")
            .RequirePermission(NotificationsPermissions.Read);
        telegram.MapDelete("/me", async (TelegramLinks links, CancellationToken ct) => { await links.DisconnectMine(ct); return TypedResults.NoContent(); })
            .WithName("disconnectMyTelegram")
            .RequirePermission(NotificationsPermissions.Read);
        telegram.MapGet("/people", (string? q, TelegramLinks links, CancellationToken ct) => links.People(q, ct))
            .WithName("listTelegramPeople")
            .WithDescription("Люди в області: пошук за ПІБ (від 3 символів) або, без пошуку, ті, кого підключено за кодом чи кому видано чинний код. Показ — у журналі доступу.")
            .RequireFeature(NotificationsModule.TelegramFeature.Key)
            .RequirePermission(NotificationsPermissions.TelegramManage);
        telegram.MapPost("/people/{personId:guid}/code", (Guid personId, TelegramConsentRequest body, TelegramLinks links, CancellationToken ct) => links.IssueFor(personId, body, ct))
            .WithName("issueTelegramCode")
            .WithDescription("Код для папірця людині без облікового запису (72 години). Коди: 404 person_not_found (чужа область), 422 telegram_has_account, telegram_consent_required.")
            .RequireFeature(NotificationsModule.TelegramFeature.Key)
            .RequirePermission(NotificationsPermissions.TelegramManage);
        telegram.MapDelete("/people/{personId:guid}", async (Guid personId, TelegramLinks links, CancellationToken ct) => { await links.DisconnectFor(personId, ct); return TypedResults.NoContent(); })
            .WithName("disconnectTelegramPerson")
            .RequirePermission(NotificationsPermissions.TelegramManage);
        telegram.MapGet("/test", (TelegramLinks links, CancellationToken ct) => links.TestMessages(ct))
            .WithName("listTelegramTestMessages")
            .WithDescription("Повідомлення заглушки (останні 100). Без адаптера stub — 404.")
            .RequirePermission(NotificationsPermissions.TelegramTest);
        telegram.MapPost("/test", (TelegramTestRequest body, TelegramLinks links, CancellationToken ct) => links.TestSend(body, ct))
            .WithName("sendTelegramTestMessage")
            .WithDescription("Повідомлення боту «від імені чату» (лише заглушка): код прив'язки, /stop. Одразу обробляється й відправляється черга.")
            .RequirePermission(NotificationsPermissions.TelegramTest);

        // Перегляд welcome-листа адаптації: рендер шаблону живе тут, Onboarding на Notifications не посилається (TDD зрізу 4).
        var onboarding = api.MapGroup("/onboarding").WithTags("Onboarding");
        onboarding.MapGet("/cases/{id:guid}/welcome-letter", (Guid id, IDispatcher d, CancellationToken ct) => d.Query(new GetWelcomePreviewQuery(id), ct))
            .WithName("getOnboardingWelcomeLetter")
            .RequireFeature("onboarding")
            .RequirePermission("onboarding.case.write");
    }
}
