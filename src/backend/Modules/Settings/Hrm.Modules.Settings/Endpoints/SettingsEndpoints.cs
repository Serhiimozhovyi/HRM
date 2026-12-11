using Hrm.Modules.Settings.Application;
using Hrm.Platform.Features;
using Hrm.Platform.Idempotency;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Mvc;

namespace Hrm.Modules.Settings.Endpoints;

public sealed record SetToggleRequest(bool Enabled);

/// <summary><c>version</c> — з <c>GET /settings/values</c> (0 — рядка ще немає). Можна передати лише <c>toggles</c>, лише <c>settings</c> чи обидва.</summary>
public sealed record ApplySettingsBatchRequest(IReadOnlyList<SettingsBatchToggle>? Toggles, IReadOnlyList<SettingsBatchValue>? Settings);

internal static class SettingsEndpoints
{
    public static void Map(IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/settings").WithTags("Settings");

        g.MapGet("/toggles", (IDispatcher d, CancellationToken ct) => d.Query(new ListTogglesQuery(), ct))
            .WithName("listToggles")
            .RequirePermission(SettingsPermissions.ToggleRead);

        g.MapPut("/toggles/{key}", (string key, SetToggleRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new SetToggleCommand(key, body.Enabled), ct))
            .WithName("setToggle")
            .RequirePermission(SettingsPermissions.ToggleWrite);

        g.MapGet("/values", (IDispatcher d, CancellationToken ct) => d.Query(new ListSettingsQuery(), ct))
            .WithName("listSettings")
            .WithSummary("Тогли й налаштування, що редагуються через API, з поточними значеннями, межами й версіями.")
            .RequirePermission(SettingsPermissions.ToggleRead);

        g.MapPost("/batch", (ApplySettingsBatchRequest body, [FromHeader(Name = IdempotencyEndpointExtensions.HeaderName)] string? idempotencyKey,
                IDispatcher d, CancellationToken ct) => d.Send(new ApplySettingsBatchCommand(body.Toggles, body.Settings), ct))
            .WithName("applySettingsBatch")
            .WithSummary("Атомарно зберегти кілька тоглів і налаштувань: усе або нічого.")
            .WithDescription(
                "Кожен елемент несе version з GET /settings/values (оптимістичне блокування). Дозволи: тогли й технічні налаштування — settings.toggle.write, налаштування кадрової політики — settings.setting.write (кожен елемент перевіряється окремо: інакше 422 з кодом toggle_not_editable чи setting_not_editable по ключу). Спершу перевіряються всі елементи " +
                "(ключ, тип, межі, перевірки вмикання тоглів): помилка хоча б одного — 422 settings_batch_invalid з errors[{kind, key, code, message}], " +
                "нічого не змінено. Потім версії: розбіжність — 409 settings_version_conflict з conflicts[{kind, key, expectedVersion, currentVersion}], " +
                "нічого не змінено. Інакше всі зміни в одній транзакції, у журналі змін по запису на кожен змінений елемент; незмінені елементи " +
                "не пишуться. До 100 елементів. Idempotency-Key необов'язковий: повтор повертає ту саму відповідь. Метод POST, а не PUT, бо ADR-0019 " +
                "дозволяє ключ ідемпотентності лише на POST.")
            .Produces<SettingsBatchResult>()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .RequireFeature(SettingsFeatureKeys.Batch).RequireAnyPermission(SettingsPermissions.ToggleWrite, SettingsPermissions.SettingWrite)
            .WithIdempotency(required: false);
    }
}
