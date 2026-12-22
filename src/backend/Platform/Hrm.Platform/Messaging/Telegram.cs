namespace Hrm.Platform.Messaging;

/// <summary>
/// Канал Telegram (ADR-0040): адаптер обирає лише конфігурація <c>Notifications:Telegram:Adapter</c>. Порт бота живе в Notifications; тут — спільне для модулів, які не
/// посилаються на Notifications (Veterans, Development).
/// </summary>
public static class TelegramAdapters
{
    /// <summary>Каналу немає: нічого не надсилається, дописи публікують вручну.</summary>
    public const string Manual = "manual";

    /// <summary>Заглушка: лише Local, CI, Testing і з <c>AllowStub=true</c>; повідомлення видно на сторінці «Тестовий Telegram».</summary>
    public const string Stub = "stub";

    /// <summary>Зарезервовано для справжнього бота: поки не реалізовано, хост з ним не стартує (Q-13).</summary>
    public const string Bot = "bot";

    public const string AdapterKey = "Notifications:Telegram:Adapter";
    public const string AllowStubKey = "Notifications:Telegram:AllowStub";

    /// <summary>Ім'я бота без «@» для посилання <c>t.me</c> (необов'язкове).</summary>
    public const string BotUsernameKey = "Notifications:Telegram:BotUsername";

    /// <summary>Канал дописів ветеранського напряму: <c>@назва</c> або id.</summary>
    public const string VeteransChannelKey = "Notifications:Telegram:VeteransChannel";
    public static readonly IReadOnlyList<string> StubEnvironments = ["Local", "CI", "Testing"];

    public static string Configured(IConfiguration configuration)
    {
        var value = (configuration[AdapterKey] ?? "").Trim().ToLowerInvariant();
        return value.Length == 0 ? Manual : value;
    }

    public static bool IsConnected(IConfiguration configuration) => Configured(configuration) != Manual;

    public static string? VeteransChannel(IConfiguration configuration) =>
        string.IsNullOrWhiteSpace(configuration[VeteransChannelKey]) ? null : configuration[VeteransChannelKey]!.Trim();

    /// <summary>Помилка конфігурації; null — гаразд.</summary>
    public static string? Error(IConfiguration configuration, string environment) => Configured(configuration) switch
    {
        Manual => null,
        Stub when string.Equals(configuration[AllowStubKey]?.Trim(), "true", StringComparison.OrdinalIgnoreCase)
                  && StubEnvironments.Contains(environment, StringComparer.OrdinalIgnoreCase) => null,
        Stub => $"{AdapterKey}=stub дозволено лише в середовищах {string.Join(", ", StubEnvironments)} і з {AllowStubKey}=true.",
        Bot => $"{AdapterKey}=bot: адаптер Telegram-бота ще не реалізовано, чекаємо погодження ІТ і СБ (Q-13).",
        var other => $"{AdapterKey}: невідомий адаптер «{other}» (manual або stub)."
    };
}

/// <summary>
/// Кого HRM сповістить месенджером без облікового запису. Реалізує Notifications; модуль-джерело питає лише факт, без id чату. Канал вимкнено — порожньо.
/// </summary>
public interface IMessengerReach
{
    /// <summary>Особи Org з прив'язаним чатом серед <paramref name="personIds"/>; null — усі прив'язані.</summary>
    Task<IReadOnlySet<Guid>> LinkedPersons(IReadOnlyCollection<Guid>? personIds, CancellationToken ct = default);
}
