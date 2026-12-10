using System.Text.RegularExpressions;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Platform.Domain;

namespace Hrm.Modules.Recruiting.Application;

/// <summary>
/// Розібраний рядок пошуку <c>q</c> (TDD «API для інтерфейсу найму»). Один рядок може мати кілька трактувань: «12345» — це
/// номер кандидата й найму і водночас частина телефону.
/// </summary>
public sealed record SearchTerm(
    Guid? Id, long? CandidateNumber, long? ApplicationNumber, string? PhoneDigits, string? Email, string? Name)
{
    /// <summary>Нормалізований вигляд для відбитка курсора (не містить нічого, чого не було в запиті).</summary>
    public string Canonical => $"{Id}|{CandidateNumber}|{ApplicationNumber}|{PhoneDigits}|{Email}|{Name}";
}

public static partial class SearchTermParser
{
    public const int MinLength = 3;

    // [0-9], а не \d: \d у .NET збігається й з іншими цифрами Unicode («١٢٣»), і long.Parse тоді впав би з 500.
    [GeneratedRegex(@"^(?<p>[КкKkНнNnHh#])?\s*-?\s*(?<d>[0-9]{1,7})$")]
    private static partial Regex NumberPattern();

    /// <summary>
    /// Порожній <paramref name="q"/> — <c>null</c>. UUID → id кандидата чи найму; <c>К-1042</c>, <c>#1042</c>, <c>1042</c> → номер
    /// (префікс К — кандидат, Н — найм, без префікса чи «#» — обидва); від 5 цифр після вилучення «+ ( ) - пробілів» → частина
    /// телефону (вхідний нуль національного формату відкидається: «067 123» знаходить 380671234567); з «@» → частина email;
    /// інше ≥ 3 символів → ПІБ (нижній регістр, транслітерація КМУ 2010). Коротше — 400 <c>search_too_short</c>.
    /// </summary>
    public static SearchTerm? Parse(string? q)
    {
        var text = q?.Trim();
        if (string.IsNullOrEmpty(text)) return null;

        if (Guid.TryParse(text, out var id)) return new SearchTerm(id, null, null, null, null, null);

        var match = NumberPattern().Match(text);
        if (match.Success)
        {
            var number = long.Parse(match.Groups["d"].Value, System.Globalization.CultureInfo.InvariantCulture);
            var digits = match.Groups["d"].Value;
            if (match.Groups["p"].Success)
            {
                return char.ToLowerInvariant(match.Groups["p"].Value[0]) switch
                {
                    'к' or 'k' => new SearchTerm(null, number, null, null, null, null),
                    'н' or 'n' or 'h' => new SearchTerm(null, null, number, null, null, null),
                    _ => new SearchTerm(null, number, number, null, null, null)
                };
            }
            // 5–7 цифр без префікса: і номер, і частина телефону.
            return new SearchTerm(null, number, number, digits.Length >= 5 ? PhonePart(digits) : null, null, null);
        }

        if (text.Contains('@'))
        {
            if (text.Length < MinLength) throw TooShort();
            return new SearchTerm(null, null, null, null, text.ToLowerInvariant(), null);
        }

        if (text.All(c => char.IsAsciiDigit(c) || c is '+' or '(' or ')' or '-' or ' ' or '.'))
        {
            var digits = new string(text.Where(char.IsAsciiDigit).ToArray());
            if (digits.Length < 5) throw TooShort();
            return new SearchTerm(null, null, null, PhonePart(digits), null, null);
        }

        if (text.Length < MinLength) throw TooShort();
        var name = CandidateNormalizer.Name(text);
        if (name.Length == 0) throw TooShort();
        return new SearchTerm(null, null, null, null, null, name);
    }

    /// <summary>Телефони зберігаються як <c>380XXXXXXXXX</c>: національний нуль («067…») відкидається, щоб «067123» знайшов «…67123».</summary>
    private static string PhonePart(string digits) => digits.Length > 1 && digits[0] == '0' ? digits[1..] : digits;

    private static AppException TooShort() =>
        new("search_too_short", "Рядок пошуку закороткий: введіть щонайменше 3 символи (для телефону — 5 цифр).", 400);
}
