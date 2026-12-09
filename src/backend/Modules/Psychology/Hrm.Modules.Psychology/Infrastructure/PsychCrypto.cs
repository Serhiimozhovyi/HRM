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
public sealed class PsychCrypto([FromKeyedServices(FieldProtectionRegistration.PsychKey)] IFieldProtector protector)
{
    public static string Context(string table, Guid id, string field) => $"psych.{table}:{id}:{field}";

    public string Protect(string table, Guid id, string field, string plaintext) => protector.Protect(plaintext, Context(table, id, field));

    public string? ProtectOrNull(string table, Guid id, string field, string? plaintext) =>
        string.IsNullOrEmpty(plaintext) ? null : protector.Protect(plaintext, Context(table, id, field));

    public string Unprotect(string table, Guid id, string field, string ciphertext) => protector.Unprotect(ciphertext, Context(table, id, field));

    public string? UnprotectOrNull(string table, Guid id, string field, string? ciphertext) =>
        string.IsNullOrEmpty(ciphertext) ? null : protector.Unprotect(ciphertext, Context(table, id, field));

    public string UserHash(Guid userId) => protector.BlindIndex(BlindIndexPurposes.PsychUser, userId.ToString("D"));

    public string PersonHash(Guid personId) => protector.BlindIndex(BlindIndexPurposes.PsychPerson, personId.ToString("D"));

    public bool IsProtected(string value) => protector.IsProtected(value);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string ProtectJson<T>(string table, Guid id, string field, T value) =>
        Protect(table, id, field, JsonSerializer.Serialize(value, Json));

    public T? UnprotectJson<T>(string table, Guid id, string field, string ciphertext) =>
        JsonSerializer.Deserialize<T>(Unprotect(table, id, field, ciphertext), Json);
}
