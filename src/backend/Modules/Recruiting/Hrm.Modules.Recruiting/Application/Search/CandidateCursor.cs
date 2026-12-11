using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Hrm.Platform.Domain;

namespace Hrm.Modules.Recruiting.Application;

/// <summary>
/// Курсор keyset-сторінки: <c>{f, d, v, id, h}</c> у base64url JSON. <c>f</c> — поле сортування, <c>d</c> — напрям обходу після
/// цієї точки (для <c>prevCursor</c> він протилежний до напряму сортування), <c>v</c> — значення поля останнього рядка, <c>id</c> —
/// його id, <c>h</c> — відбиток запиту без курсора. Курсор з іншим запитом — 400 <c>cursor_invalid</c>. При сортуванні за ПІБ у
/// курсорі ПІБ: він ходить лише в тілі POST, не в URL.
/// </summary>
public sealed record CandidateCursor(
    [property: JsonPropertyName("f")] string Field,
    [property: JsonPropertyName("d")] string Direction,
    [property: JsonPropertyName("v")] string? Value,
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("h")] string Hash)
{
    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public string Encode() =>
        Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(this, Json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>Розбирає курсор і перевіряє відбиток запиту; будь-яка вада — <c>cursor_invalid</c>.</summary>
    public static CandidateCursor Decode(string text, string expectedHash)
    {
        try
        {
            var padded = text.Replace('-', '+').Replace('_', '/');
            padded = padded.PadRight(padded.Length + (4 - padded.Length % 4) % 4, '=');
            var cursor = JsonSerializer.Deserialize<CandidateCursor>(Convert.FromBase64String(padded), Json);
            if (cursor is { Field: not null, Direction: not null, Hash: not null } && cursor.Hash == expectedHash
                && cursor.Direction is "asc" or "desc")
                return cursor;
        }
        catch (Exception ex) when (ex is FormatException or JsonException or ArgumentException) { }
        throw Invalid();
    }

    /// <summary>Значення курсора за номером; не число — <c>cursor_invalid</c> (а не 500).</summary>
    public long NumberValue() =>
        long.TryParse(Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n)
            ? n : throw Invalid();

    /// <summary>Значення курсора за ПІБ.</summary>
    public string NameValue() => Value ?? throw Invalid();

    /// <summary>
    /// Значення курсора за <c>nextDueAt</c>: <c>null</c> — рядок без строку; інакше дата ISO 8601 з будь-яким зсувом, приведена до UTC
    /// (Npgsql приймає для <c>timestamptz</c> лише нульовий зсув). Не дата — <c>cursor_invalid</c>.
    /// </summary>
    public DateTimeOffset? DueValue()
    {
        if (Value is null) return null;
        return DateTimeOffset.TryParse(Value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var parsed)
            ? parsed.ToUniversalTime()
            : throw Invalid();
    }

    public static AppException Invalid() =>
        new("cursor_invalid", "Курсор не відповідає запиту. Почніть перегляд спочатку.", 400);

    /// <summary>Перші 16 байтів SHA-256 нормалізованого запиту без курсора (hex).</summary>
    public static string HashOf(string canonicalRequest) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalRequest))[..16]);
}
