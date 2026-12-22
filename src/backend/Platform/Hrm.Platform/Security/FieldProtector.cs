using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Hrm.Platform.Security;

/// <summary>
/// Шифрування полів у застосунку (SDR-0001, п. 2) і blind index для зіставлення без розшифрування.
/// Шифротекст має вигляд <c>v{версія ключа}:{base64(nonce|tag|шифротекст)}</c>: версія дозволяє ротацію ключа.
/// </summary>
public interface IFieldProtector
{
    /// <summary>Поточна версія ключа шифрування (її отримують нові значення).</summary>
    int CurrentVersion { get; }

    /// <summary>
    /// AES-GCM поточним ключем. Для порожнього значення повертає порожній рядок. <paramref name="context"/> — додаткові дані
    /// AEAD (напр. id запису й шлях поля): шифротекст, перенесений в інший запис чи поле, не розшифровується.
    /// </summary>
    string Protect(string plaintext, string? context = null);

    /// <summary>
    /// Розшифровує значення будь-якої відомої версії ключа з тим самим <paramref name="context"/>, що й при шифруванні;
    /// чужий, пошкоджений або перенесений з іншого контексту шифротекст — CryptographicException.
    /// </summary>
    string Unprotect(string protectedValue, string? context = null);

    /// <summary>true, якщо значення є шифротекстом цього протектора (префікс версії).</summary>
    bool IsProtected(string value);

    /// <summary>true, якщо значення зашифровано не поточним ключем (кандидат на перешифрування).</summary>
    bool NeedsRotation(string protectedValue);

    /// <summary>
    /// HMAC-SHA256 (hex, нижній регістр): детермінований, не розшифровується. Ключ для кожного призначення
    /// (<see cref="BlindIndexPurposes"/>) виводиться з Encryption:BlindIndexKey через HKDF-SHA256, тож хеші різних
    /// призначень (РНОКПП, коди підтвердження) не зіставляються між собою.
    /// </summary>
    string BlindIndex(string purpose, string value);
}

/// <summary>Призначення blind index: кожне має власний ключ, виведений HKDF з Encryption:BlindIndexKey.</summary>
public static class BlindIndexPurposes
{
    /// <summary>РНОКПП: зв'язок «майбутнього працівника» з 1С (org.person.tax_id_hash).</summary>
    public const string TaxId = "tax-id";

    /// <summary>Хеш одноразового коду підтвердження (portal.otp).</summary>
    public const string Otp = "otp";

    /// <summary>Хеш одноразового коду прив'язки Telegram (notify.telegram_code).</summary>
    public const string TelegramCode = "telegram-code";

    /// <summary>Відбиток запиту платформної ідемпотентності (<c>platform.idempotency_key.request_hash</c>): тіло містить ПД.</summary>
    public const string Idempotency = "idempotency";

    /// <summary>Психологія: зв'язок клієнта з користувачем HRM (HMAC від UserId); ключ домену <c>psych</c>.</summary>
    public const string PsychUser = "psych-user";

    /// <summary>Психологія: зв'язок клієнта з особою Org (HMAC від org.person.id); ключ домену <c>psych</c>.</summary>
    public const string PsychPerson = "psych-person";

    /// <summary>Психологія: непрозорий ключ дедуплікації сповіщення (id запису + вид + одержувач); ключ домену <c>psych</c>.</summary>
    public const string PsychNotify = "psych-notify";

    /// <summary>Психологія: sub головного психолога з конфігурації в журналі доступу (bootstrap); ключ домену <c>psych</c>.</summary>
    public const string PsychSubject = "psych-subject";

    /// <summary>Психологія: зв'язок картки психодіагностики з заявкою Recruiting (HMAC від applicationId); ключ домену <c>psych</c>.</summary>
    public const string PsychApplication = "psych-application";

    /// <summary>Психологія: умовний код рядка черги психслужби (F-701, HMAC від applicationId, окреме від <see cref="PsychApplication"/>); ключ домену <c>psych</c>.</summary>
    public const string PsychQueueCode = "psych-queue-code";

    /// <summary>
    /// Психологія: токен «вже відповів» анонімного опитування заходу (HMAC від client_id + event_id); власний ключ HKDF, тож токен не
    /// зіставляється з <c>psych-user</c>/<c>psych-person</c> і без ключа модуля не відкривається (ADR-0026).
    /// </summary>
    public const string PsychFeedback = "psych-feedback";

    /// <summary>
    /// Психологія: історія кандидата між вакансіями (HMAC від candidateId Recruiting або від нормалізованих ПІБ і дати народження ручної
    /// картки); ключ домену <c>psych</c>.
    /// </summary>
    public const string PsychCandidate = "psych-candidate";
}

public sealed class FieldProtectionOptions
{
    public const string Section = "Encryption";

    /// <summary>Поточний ключ AES-256, base64 (32 байти).</summary>
    public string? FieldKey { get; set; }

    /// <summary>Версія поточного ключа (за замовчуванням 1).</summary>
    public int FieldKeyVersion { get; set; } = 1;

    /// <summary>Попередні ключі для розшифрування: версія → base64. Ротація: старий ключ переїжджає сюди.</summary>
    public Dictionary<string, string> RetiredFieldKeys { get; set; } = [];

    /// <summary>Ключ HMAC для blind index, base64 (щонайменше 32 байти).</summary>
    public string? BlindIndexKey { get; set; }
}

public sealed class FieldProtector : IFieldProtector
{
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private readonly Dictionary<int, byte[]> _keys;
    private readonly byte[] _blindKey;
    private readonly string? _domain;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> _purposeKeys = new(StringComparer.Ordinal);

    /// <param name="options">Майстер-ключі секції конфігурації.</param>
    /// <param name="domain">
    /// Домен ключів (напр. <c>psych</c>): ключ AES версії n = HKDF-SHA256(майстер, info <c>hrm-field:{domain}:v{n}</c>), blind index —
    /// HKDF(info <c>hrm-blind-index:{domain}:{призначення}</c>). Навіть з тим самим майстер-ключем, що й платформний, шифротексти
    /// різних доменів не взаємозамінні. Без домену (платформа) ключі використовуються як є.
    /// </param>
    public FieldProtector(FieldProtectionOptions options, string? domain = null)
    {
        _domain = domain;
        if (string.IsNullOrWhiteSpace(options.FieldKey))
            throw new InvalidOperationException("Не задано Encryption:FieldKey (base64, 32 байти).");
        if (string.IsNullOrWhiteSpace(options.BlindIndexKey))
            throw new InvalidOperationException("Не задано Encryption:BlindIndexKey (base64, щонайменше 32 байти).");
        if (options.FieldKeyVersion < 1)
            throw new InvalidOperationException("Encryption:FieldKeyVersion має бути додатним числом.");

        _keys = [];
        foreach (var (version, value) in options.RetiredFieldKeys)
        {
            if (!int.TryParse(version, out var number) || number < 1)
                throw new InvalidOperationException($"Encryption:RetiredFieldKeys: некоректна версія «{version}».");
            _keys[number] = Derive(ParseKey(value, 32, $"Encryption:RetiredFieldKeys:{version}"), number);
        }
        _keys[options.FieldKeyVersion] = Derive(ParseKey(options.FieldKey, 32, "Encryption:FieldKey"), options.FieldKeyVersion);
        _blindKey = ParseKey(options.BlindIndexKey, 32, "Encryption:BlindIndexKey", minimumOnly: true);
        CurrentVersion = options.FieldKeyVersion;
    }

    public int CurrentVersion { get; }

    private byte[] Derive(byte[] master, int version) =>
        _domain is null
            ? master
            : HKDF.DeriveKey(HashAlgorithmName.SHA256, master, 32, salt: null, info: Encoding.UTF8.GetBytes($"hrm-field:{_domain}:v{version}"));

    public string Protect(string plaintext, string? context = null)
    {
        if (plaintext.Length == 0) return "";
        var data = Encoding.UTF8.GetBytes(plaintext);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var cipher = new byte[data.Length];
        var tag = new byte[TagSize];
        using (var aes = new AesGcm(_keys[CurrentVersion], TagSize))
            aes.Encrypt(nonce, data, cipher, tag, Aad(CurrentVersion, context));
        var payload = new byte[NonceSize + TagSize + cipher.Length];
        nonce.CopyTo(payload, 0);
        tag.CopyTo(payload, NonceSize);
        cipher.CopyTo(payload, NonceSize + TagSize);
        return $"v{CurrentVersion}:{Convert.ToBase64String(payload)}";
    }

    public string Unprotect(string protectedValue, string? context = null)
    {
        if (protectedValue.Length == 0) return "";
        var (version, payload) = Parse(protectedValue);
        if (!_keys.TryGetValue(version, out var key))
            throw new CryptographicException($"Невідома версія ключа шифрування: v{version}.");
        if (payload.Length < NonceSize + TagSize) throw new CryptographicException("Шифротекст пошкоджено.");
        var nonce = payload.AsSpan(0, NonceSize);
        var tag = payload.AsSpan(NonceSize, TagSize);
        var cipher = payload.AsSpan(NonceSize + TagSize);
        var data = new byte[cipher.Length];
        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(nonce, cipher, tag, data, Aad(version, context));
        return Encoding.UTF8.GetString(data);
    }

    public bool IsProtected(string value) => TryParse(value, out _, out _);

    public bool NeedsRotation(string protectedValue) =>
        TryParse(protectedValue, out var version, out _) && version != CurrentVersion;

    public string BlindIndex(string purpose, string value)
    {
        if (string.IsNullOrWhiteSpace(purpose)) throw new ArgumentException("Призначення blind index обов'язкове.", nameof(purpose));
        var key = _purposeKeys.GetOrAdd(purpose, p =>
            HKDF.DeriveKey(HashAlgorithmName.SHA256, _blindKey, 32, salt: null, info: Encoding.UTF8.GetBytes(_domain is null ? $"hrm-blind-index:{p}" : $"hrm-blind-index:{_domain}:{p}")));
        return Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(value)));
    }

    // Версія ключа й контекст запису входять у додаткові дані AEAD: підміна префікса не дає розшифрувати значення іншим
    // ключем, а шифротекст, скопійований в інший запис чи поле, не розшифровується.
    private byte[] Aad(int version, string? context)
    {
        var prefix = _domain is null ? $"hrm-field:v{version}" : $"hrm-field:{_domain}:v{version}";
        return Encoding.UTF8.GetBytes(context is null ? prefix : $"{prefix}|{context}");
    }

    private static (int Version, byte[] Payload) Parse(string value) =>
        TryParse(value, out var version, out var payload)
            ? (version, payload)
            : throw new CryptographicException("Значення не є шифротекстом поля.");

    private static bool TryParse(string value, out int version, out byte[] payload)
    {
        version = 0;
        payload = [];
        if (value.Length < 4 || value[0] != 'v') return false;
        var colon = value.IndexOf(':');
        if (colon < 2 || !int.TryParse(value.AsSpan(1, colon - 1), out version)) return false;
        try { payload = Convert.FromBase64String(value[(colon + 1)..]); }
        catch (FormatException) { return false; }
        return true;
    }

    private static byte[] ParseKey(string base64, int size, string name, bool minimumOnly = false)
    {
        byte[] bytes;
        try { bytes = Convert.FromBase64String(base64.Trim()); }
        catch (FormatException) { throw new InvalidOperationException($"{name}: не base64."); }
        if (minimumOnly ? bytes.Length < size : bytes.Length != size)
            throw new InvalidOperationException($"{name}: потрібно {(minimumOnly ? "щонайменше " : "")}{size} байтів, задано {bytes.Length}.");
        return bytes;
    }
}

public static class FieldProtectionRegistration
{
    /// <summary>Ключ keyed-сервісу протектора модуля Psychology (окремі секрети, домен HKDF <c>psych</c>).</summary>
    public const string PsychKey = "psych";

    /// <summary>
    /// Реєструє keyed-сервіс <see cref="IFieldProtector"/> зі своєю секцією секретів і доменом ключів. Створюється ліниво:
    /// відсутній ключ не зупиняє хост, а робить модуль недоступним (перевіряє сам модуль через <see cref="TryCreateDomain"/>).
    /// </summary>
    public static IServiceCollection AddDomainFieldProtection(this IServiceCollection services, IConfiguration configuration, string key, string section, string domain)
    {
        services.AddKeyedSingleton<IFieldProtector>(key, (_, _) =>
            new FieldProtector(configuration.GetSection(section).Get<FieldProtectionOptions>() ?? new(), domain));
        return services;
    }

    /// <summary>Перевіряє, що секція ключів домену коректна; повертає причину або null.</summary>
    public static string? TryCreateDomain(IConfiguration configuration, string section, string domain)
    {
        try
        {
            var p = new FieldProtector(configuration.GetSection(section).Get<FieldProtectionOptions>() ?? new(), domain);
            return p.Unprotect(p.Protect("hrm", "check"), "check") == "hrm" ? null : "шифрування не працює";
        }
        catch (Exception ex) when (ex is InvalidOperationException or CryptographicException)
        {
            return ex.Message;
        }
    }

    /// <summary>
    /// Реєструє <see cref="IFieldProtector"/>. Ключі лише з конфігурації (Key Vault; у Local — appsettings.Local.json).
    /// Відсутній або некоректний ключ зупиняє старт хоста.
    /// </summary>
    public static IServiceCollection AddFieldProtection(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<FieldProtectionOptions>(configuration.GetSection(FieldProtectionOptions.Section));
        services.TryAddSingleton<IFieldProtector>(sp =>
            new FieldProtector(configuration.GetSection(FieldProtectionOptions.Section).Get<FieldProtectionOptions>() ?? new()));
        services.AddHostedService<FieldProtectionStartupCheck>();
        return services;
    }

    private sealed class FieldProtectionStartupCheck(IServiceProvider services, IHostEnvironment env) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            // Збірка генерує OpenAPI, запускаючи хост без секретів (GetDocument.Insider): ключі там не потрібні.
            if (System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name == "GetDocument.Insider") return Task.CompletedTask;
            var protector = services.GetRequiredService<IFieldProtector>();
            if (protector.Unprotect(protector.Protect("hrm")) != "hrm")
                throw new InvalidOperationException($"Шифрування полів не працює в середовищі {env.EnvironmentName}.");
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
