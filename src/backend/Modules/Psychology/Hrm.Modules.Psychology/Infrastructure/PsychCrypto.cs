using System.Text.Json;
using Hrm.Platform.Security;

namespace Hrm.Modules.Psychology.Infrastructure;

public sealed record ClientIdentity(Guid? UserId, Guid? PersonId);

public sealed record OrgSnapshot(string? Enterprise, string? Department, string? Position, string Source);

/// <summary>
/// Шифрування полів Psychology ключем домену <c>psych</c> (окремі секрети, HKDF) з AAD <c>psych.{таблиця}:{id}:{поле}</c>:
/// шифротекст не переноситься в інший запис чи поле, а платформний протектор його не розшифрує. HMAC-зв'язки з людиною —
/// blind index призначень <c>psych-user</c> і <c>psych-person</c>.
/// </summary>
public sealed class PsychCrypto
{
    // Протектор створюється за першого використання: з некоректним ключем конструктор кидає, а сервіси Psychology
    // резолвляться під час прив'язки параметрів ендпоінта — раніше, ніж фільтр доступності віддасть 503.
    private readonly Func<IFieldProtector> _factory;
    private IFieldProtector? _protector;
    private IFieldProtector Protector => _protector ??= _factory();

    public PsychCrypto(IServiceProvider services) =>
        _factory = () => services.GetRequiredKeyedService<IFieldProtector>(FieldProtectionRegistration.PsychKey);

    private PsychCrypto(IFieldProtector protector) => _factory = () => protector;

    /// <summary>Для тестів: конкретний протектор домену <c>psych</c>.</summary>
    public static PsychCrypto With(IFieldProtector protector) => new(protector);

    public static string Context(string table, Guid id, string field) => $"psych.{table}:{id}:{field}";

    public string Protect(string table, Guid id, string field, string plaintext) => Protector.Protect(plaintext, Context(table, id, field));

    public string? ProtectOrNull(string table, Guid id, string field, string? plaintext) =>
        string.IsNullOrEmpty(plaintext) ? null : Protector.Protect(plaintext, Context(table, id, field));

    public string Unprotect(string table, Guid id, string field, string ciphertext) => Protector.Unprotect(ciphertext, Context(table, id, field));

    public string? UnprotectOrNull(string table, Guid id, string field, string? ciphertext) =>
        string.IsNullOrEmpty(ciphertext) ? null : Protector.Unprotect(ciphertext, Context(table, id, field));

    public string UserHash(Guid userId) => Protector.BlindIndex(BlindIndexPurposes.PsychUser, userId.ToString("D"));

    public string PersonHash(Guid personId) => Protector.BlindIndex(BlindIndexPurposes.PsychPerson, personId.ToString("D"));

    /// <summary>HMAC sub із конфігурації (bootstrap головного психолога): у журналі видно, що діяла конфігурація, без самого sub.</summary>
    public string SubjectHash(string subject) => Protector.BlindIndex(BlindIndexPurposes.PsychSubject, subject);

    /// <summary>
    /// Непрозорий ключ дедуплікації сповіщення (<c>notify.inbox_item.dedupe_key</c>, <c>notify.email_outbox.dedupe_key</c>): HMAC
    /// від id запису, виду й одержувача. Схему <c>notify</c> читає hrm_app — сирий id запису зв'язав би клієнта з психологом.
    /// </summary>
    public string NotifyKey(Guid bookingId, string kind, string recipient) =>
        "care:" + Protector.BlindIndex(BlindIndexPurposes.PsychNotify, $"{bookingId:D}:{kind}:{recipient}");

    public bool IsProtected(string value) => Protector.IsProtected(value);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string ProtectJson<T>(string table, Guid id, string field, T value) =>
        Protect(table, id, field, JsonSerializer.Serialize(value, Json));

    public T? UnprotectJson<T>(string table, Guid id, string field, string ciphertext) =>
        JsonSerializer.Deserialize<T>(Unprotect(table, id, field, ciphertext), Json);
}
