using System.Security.Cryptography;
using System.Text;

namespace Hrm.Modules.CandidatePortal.Domain;

/// <summary>Токени посилань і сесій (256 біт, base64url), їхні хеші й одноразові коди (ADR-0013). У БД лише хеші.</summary>
public static class PortalTokens
{
    /// <summary>Довжина base64url без доповнення для 32 байтів.</summary>
    public const int TokenLength = 43;

    public static string NewToken() => Base64Url(RandomNumberGenerator.GetBytes(32));

    /// <summary>SHA-256 (hex) токена: токен має 256 біт ентропії, тож соління не потрібне.</summary>
    public static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    /// <summary>Швидка перевірка форми до звернення в БД; сторонній текст не дає жодної відповіді, крім 404.</summary>
    public static bool LooksLikeToken(string? token) =>
        token is { Length: TokenLength } && token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    /// <summary>Шестицифровий код підтвердження.</summary>
    public static string NewCode() => RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");

    public static bool FixedTimeEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
