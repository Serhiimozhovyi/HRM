using Hrm.Modules.Notifications.Domain;
using Hrm.Modules.Notifications.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace Hrm.Modules.Notifications.Application;

// Порт бота (ADR-0042, ADR-0011): адаптери manual і stub. Справжній адаптер Bot API додається після погодження ІТ і СБ; методи порту відповідають його операціям.

/// <summary>Вхідне повідомлення боту. <see cref="Private"/> = false — груповий чат: бот на нього не відповідає.</summary>
public sealed record TelegramUpdate(long Id, string ChatId, bool Private, string Text);

/// <summary>Надіслане повідомлення; <see cref="Url"/> — посилання на допис публічного каналу, якщо воно є.</summary>
public sealed record TelegramSent(string? Url);

/// <summary>Збій адаптера: <see cref="Reason"/> — код без тексту й адрес, <see cref="Permanent"/> — повтор не допоможе, <see cref="Blocked"/> — людина заблокувала бота.</summary>
public sealed class TelegramException(string reason, bool permanent = false, bool blocked = false, TimeSpan? retryAfter = null) : Exception(reason)
{
    public string Reason { get; } = reason;
    public bool Permanent { get; } = permanent || blocked;
    public bool Blocked { get; } = blocked;
    public TimeSpan? RetryAfter { get; } = retryAfter;
}

public interface ITelegramBot
{
    string Name { get; }

    /// <summary>Надсилає простий текст у чат або канал (Bot API: <c>sendMessage</c>).</summary>
    Task<TelegramSent> Send(string chatId, string text, CancellationToken ct);

    /// <summary>
    /// Вхідні від <paramref name="offset"/> (Bot API: <c>getUpdates</c>): запит з offset підтверджує все, що перед ним, і більше його не віддає. 0 — усе непідтверджене.
    /// </summary>
    Task<IReadOnlyList<TelegramUpdate>> Updates(long offset, int limit, CancellationToken ct);
}

/// <summary>Каналу немає.</summary>
internal sealed class ManualTelegramBot : ITelegramBot
{
    public string Name => TelegramAdapters.Manual;
    public Task<TelegramSent> Send(string chatId, string text, CancellationToken ct) => throw new TelegramException("not_connected", permanent: true);
    public Task<IReadOnlyList<TelegramUpdate>> Updates(long offset, int limit, CancellationToken ct) => Task.FromResult<IReadOnlyList<TelegramUpdate>>([]);
}

/// <summary>
/// Заглушка (лише Local, CI, Testing з <c>AllowStub=true</c>): чат — таблиця <c>notify.telegram_stub_message</c>, спільна для Web і Worker, назовні нічого не йде. Чат,
/// що починається з <c>fail</c>, імітує збій, з <c>blocked</c> — заблокованого бота.
/// </summary>
internal sealed class StubTelegramBot(NotificationsDbContext db, TimeProvider time) : ITelegramBot
{
    public string Name => TelegramAdapters.Stub;

    public async Task<TelegramSent> Send(string chatId, string text, CancellationToken ct)
    {
        var key = chatId.TrimStart('@');
        if (key.StartsWith("fail", StringComparison.OrdinalIgnoreCase)) throw new TelegramException("unavailable");
        if (key.StartsWith("blocked", StringComparison.OrdinalIgnoreCase)) throw new TelegramException("blocked", blocked: true);
        var message = new TelegramStubMessage(false, chatId, text, time.GetUtcNow());
        db.TelegramStubMessages.Add(message);
        await db.SaveChangesAsync(ct);
        return new TelegramSent(chatId.StartsWith('@') ? $"https://t.me/{key}/{message.Id}" : null);
    }

    public async Task<IReadOnlyList<TelegramUpdate>> Updates(long offset, int limit, CancellationToken ct)
    {
        var open = db.TelegramStubMessages.Where(m => m.Inbound && m.HandledAt == null);
        foreach (var m in await open.Where(m => m.Id < offset).ToListAsync(ct)) m.Handled(time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return await open.Where(m => m.Id >= offset).OrderBy(m => m.Id).Take(limit).Select(m => new TelegramUpdate(m.Id, m.ChatId, true, m.Text)).ToListAsync(ct);
    }
}

/// <summary>Канал працює: адаптер підключено й тогл <c>notifications.telegram</c> увімкнено. Тогл, що лишився від іншої конфігурації, без адаптера не діє.</summary>
internal sealed class TelegramChannel(ITelegramBot bot, IFeatureToggles toggles)
{
    public async Task<bool> IsOn(CancellationToken ct) => bot.Name != TelegramAdapters.Manual && await toggles.IsEnabled(NotificationsModule.TelegramFeature.Key, ct);
}

/// <summary>Без підключеного бота тогл <c>notifications.telegram</c> не вмикається (409).</summary>
internal sealed class TelegramGuard(ITelegramBot bot) : IFeatureGuard
{
    public Task EnsureCanEnable(string key, CancellationToken ct = default) =>
        key == NotificationsModule.TelegramFeature.Key && bot.Name == TelegramAdapters.Manual
            ? throw new AppException("telegram_not_connected", "Telegram-бота ще не підключено: потрібне погодження ІТ і СБ (Q-13).", 409)
            : Task.CompletedTask;
}

internal sealed class TelegramStartupCheck(IConfiguration configuration, IHostEnvironment environment) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) =>
        TelegramAdapters.Error(configuration, environment.EnvironmentName) is { } error ? throw new InvalidOperationException(error) : Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
