using Hrm.Modules.Compensation.Application;
using Hrm.Modules.Compensation.Contracts;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Hrm.Modules.Compensation.Endpoints;

/// <summary>«Ваша загальна винагорода» (БВ-10): перегляд і надсилання C&amp;B, власне повідомлення працівника. Без ключа ідемпотентності: відповідь містить суми.</summary>
internal static class RewardEndpoints
{
    public static void Map(RouteGroupBuilder compensation)
    {
        var g = compensation.MapGroup("/rewards").RequireFeature(CompensationFeatureKeys.Rewards);

        g.MapGet("/", (int year, Guid? departmentId, string? state, string? cursor, int? limit, Rewards r, CancellationToken ct) =>
                r.List(year, departmentId, state, cursor, limit, ct))
            .WithName("listRewards")
            .WithDescription("Працівники з окладом у знімках року: ПІБ, підрозділ, посада, коли надіслано й переглянуто. Сум немає. state: sent, unsent. " +
                             "Область — comp.salary.read; кожен показ — у журналі доступу.")
            .RequirePermission(CompensationPermissionCodes.SalaryRead);
        g.MapPost("/search", (SearchRewardsRequest body, Rewards r, CancellationToken ct) => r.Search(body, ct))
            .WithName("searchRewards")
            .WithDescription("Те саме, що listRewards, за частиною ПІБ (від 2 символів, до 50 людей). ПІБ — у тілі, а не в адресі.")
            .RequirePermission(CompensationPermissionCodes.SalaryRead);
        g.MapGet("/{employmentId:guid}", (Guid employmentId, int year, Rewards r, CancellationToken ct) => r.Preview(employmentId, year, ct))
            .WithName("previewReward")
            .WithDescription("Що отримає працівник за нинішніми даними й що вже надіслано. Поза областю чи без окладу за рік — 404 reward_not_found.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(CompensationPermissionCodes.SalaryRead);
        g.MapPost("/send", (SendRewardsRequest body, Rewards r, CancellationToken ct) => r.Send(body, ct))
            .WithName("sendRewards")
            .WithDescription("Надсилає повідомлення вибраним (до 200). Уже надіслане замінюється новими цифрами. Без окладу за рік — пропущено. " +
                             "Хоч один поза областю — 404 і не надіслано нікому. 409 reward_conflict — одночасне надсилання.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequirePermission(CompensationPermissionCodes.SalaryRead);

        // Власні дані: лише вхід (access.me.read є в кожної ролі) і зв'язок з особою, як /development/me/idp.
        const string OwnData = "access.me.read";
        var me = compensation.MapGroup("/me/rewards").RequireFeature(CompensationFeatureKeys.Rewards);
        me.MapGet("/", (Rewards r, CancellationToken ct) => r.Mine(ct))
            .WithName("listMyRewards")
            .WithDescription("Надіслані мені повідомлення про винагороду за роками, без сум. Без зв'язку з особою — порожньо.")
            .RequirePermission(OwnData);
        me.MapPost("/{id:guid}/open", (Guid id, Rewards r, CancellationToken ct) => r.Open(id, ct))
            .WithName("openMyReward")
            .WithDescription("Моє повідомлення із сумами; перший перегляд запам'ятовується. Чуже — 404 reward_not_found.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(OwnData);
    }
}
