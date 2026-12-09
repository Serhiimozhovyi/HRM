using System.Globalization;
using System.Net.Mail;
using System.Text;

namespace Hrm.Modules.Recruiting.Domain;

/// <summary>
/// Нормалізація ключів для пошуку дублікатів (БВ-9): email, телефон <c>380XXXXXXXXX</c>, ПІБ латиницею
/// за транслітерацією КМУ 2010 (постанова № 55) у двох порядках слів.
/// </summary>
public static class CandidateNormalizer
{
    public static string? Email(string? value)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > 300) return null;
        return MailAddress.TryCreate(trimmed, out var address) && address.Address == trimmed && address.Host.Contains('.')
            ? trimmed.ToLowerInvariant()
            : null;
    }

    /// <summary>
    /// Лише цифри; український номер приводиться до <c>380XXXXXXXXX</c> з форматів
    /// «+38 (050) 123-45-67», «050 123 45 67», «80501234567», «501234567». Іноземний номер (10–15 цифр) лишається цифрами.
    /// Некоректний — null.
    /// </summary>
    public static string? Phone(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var digits = new string(value.Where(char.IsAsciiDigit).ToArray());
        return digits.Length switch
        {
            9 => "380" + digits,
            10 when digits[0] == '0' => "38" + digits,
            11 when digits.StartsWith("80", StringComparison.Ordinal) => "3" + digits,
            12 when digits.StartsWith("380", StringComparison.Ordinal) => digits,
            >= 10 and <= 15 => digits,
            _ => null
        };
    }

    /// <summary>Нижній регістр, транслітерація кирилиці, лише літери/цифри/дефіс, слова через один пробіл.</summary>
    public static string Name(string? value) => string.Join(' ', Tokens(value));

    /// <summary>
    /// Ключі для пошуку: «ім'я прізвище» і «прізвище ім'я» (перші два слова; по батькові не заважає) та повна форма,
    /// якщо слів більше двох.
    /// </summary>
    public static IReadOnlyList<string> NameKeys(string? fullName)
    {
        var tokens = Tokens(fullName);
        if (tokens.Count == 0) return [];
        if (tokens.Count == 1) return [tokens[0]];
        var keys = new List<string> { $"{tokens[0]} {tokens[1]}", $"{tokens[1]} {tokens[0]}" };
        if (tokens.Count > 2) keys.Add(string.Join(' ', tokens));
        return keys.Distinct().ToList();
    }

    private static List<string> Tokens(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return [];
        return value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(Token)
            .Where(t => t.Length > 0)
            .ToList();
    }

    private static string Token(string raw)
    {
        var lower = RemoveLatinDiacritics(raw.ToLowerInvariant());
        var sb = new StringBuilder();
        for (var i = 0; i < lower.Length; i++)
        {
            var ch = lower[i];
            if (IsApostrophe(ch)) continue;
            var atWordStart = sb.Length == 0 || sb[^1] == '-';
            if (ch == 'з' && i + 1 < lower.Length && lower[i + 1] == 'г')
            {
                sb.Append("zgh");
                i++;
                continue;
            }
            var mapped = Map(ch, atWordStart);
            if (mapped is not null) sb.Append(mapped);
            else if (char.IsAsciiLetterOrDigit(ch)) sb.Append(ch);
            else if (ch == '-' && sb.Length > 0 && sb[^1] != '-') sb.Append('-');
        }
        return sb.ToString().Trim('-');
    }

    private static bool IsApostrophe(char ch) => ch is '\'' or '’' or 'ʼ' or '`' or '´' or '‘';

    private static string RemoveLatinDiacritics(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            if (c is >= '\u0080' and < 'ɐ')
            {
                var decomposed = c.ToString().Normalize(NormalizationForm.FormD);
                foreach (var d in decomposed)
                    if (CharUnicodeInfo.GetUnicodeCategory(d) != UnicodeCategory.NonSpacingMark) sb.Append(d);
            }
            else sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>Таблиця КМУ 2010 для малих літер; є, ї, й, ю, я на початку слова — інакше (Ye/ie, Yi/i, Y/i, Yu/iu, Ya/ia).</summary>
    private static string? Map(char ch, bool start) => ch switch
    {
        'а' => "a", 'б' => "b", 'в' => "v", 'г' => "h", 'ґ' => "g", 'д' => "d", 'е' => "e",
        'є' => start ? "ye" : "ie", 'ж' => "zh", 'з' => "z", 'и' => "y", 'і' => "i",
        'ї' => start ? "yi" : "i", 'й' => start ? "y" : "i", 'к' => "k", 'л' => "l", 'м' => "m",
        'н' => "n", 'о' => "o", 'п' => "p", 'р' => "r", 'с' => "s", 'т' => "t", 'у' => "u", 'ф' => "f",
        'х' => "kh", 'ц' => "ts", 'ч' => "ch", 'ш' => "sh", 'щ' => "shch", 'ь' => "",
        'ю' => start ? "yu" : "iu", 'я' => start ? "ya" : "ia",
        // Російські літери трапляються в резюме: без них ключ «Иванов» втрачав би літери.
        'ы' => "y", 'э' => "e", 'ё' => "io", 'ъ' => "",
        _ => null
    };
}
