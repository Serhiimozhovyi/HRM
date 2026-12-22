using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Hrm.Modules.Recruiting.Domain;

namespace Hrm.Modules.Recruiting.Application.Ai;

/// <summary>
/// Псевдонімізація профілю для агента (SDR-0001 п. 9): профіль — вільний текст (рекрутер чи розбір резюме могли вписати
/// туди ПІБ, контакти, місто). З усіх рядків профілю прибираються відомі токени ПІБ кандидата (з можливими закінченнями
/// відмінків), його email, телефони й місто, а також будь-які email і телефони за загальним шаблоном.
/// </summary>
internal static partial class Pseudonymizer
{
    public const string Mask = "[приховано]";

    [GeneratedRegex(@"[\p{L}\p{N}._%+\-]+@[\p{L}\p{N}.\-]+\.[\p{L}]{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex EmailPattern();

    /// <summary>
    /// Телефон: починається з «+» (міжнародний) або «0»/«(0» (національний), далі 9–15 цифр із пробілами, дужками, дефісами
    /// чи крапками між ними. Роки («2015-2020») починаються з 1/2 і під шаблон не потрапляють.
    /// </summary>
    [GeneratedRegex(@"(?<![\p{L}\p{N}+])(?:\+\s?\d|\(?0)(?:[\s().\-]{0,2}\d){8,14}(?![\p{L}\p{N}])", RegexOptions.CultureInvariant)]
    private static partial Regex PhonePattern();

    public static JsonNode? Apply(JsonNode? node, Candidate candidate)
    {
        var known = KnownPattern(candidate);
        return Walk(node, known);
    }

    public static string Apply(string text, Candidate candidate) => Clean(text, KnownPattern(candidate));

    /// <summary>Розмова кількох людей: крім кандидата, приховуються імена <paramref name="others"/> (хто проводив співбесіду).</summary>
    public static string Apply(string text, Candidate candidate, IReadOnlyCollection<string> others) => Clean(text, KnownPattern(candidate, others));

    private static JsonNode? Walk(JsonNode? node, Regex? known)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var key in o.Select(p => p.Key).ToList())
                    if (o[key] is JsonValue v && v.TryGetValue<string>(out var s)) o[key] = Clean(s, known);
                    else Walk(o[key], known);
                return o;
            case JsonArray a:
                for (var i = 0; i < a.Count; i++)
                    if (a[i] is JsonValue v && v.TryGetValue<string>(out var s)) a[i] = Clean(s, known);
                    else Walk(a[i], known);
                return a;
            case JsonValue v when v.TryGetValue<string>(out var s):
                return JsonValue.Create(Clean(s, known));
            default:
                return node;
        }
    }

    private static string Clean(string text, Regex? known)
    {
        var result = EmailPattern().Replace(text, Mask);
        result = PhonePattern().Replace(result, Mask);
        return known is null ? result : known.Replace(result, Mask);
    }

    /// <summary>Токени ПІБ (від 2 літер; з можливими закінченнями відмінків), email, телефони, місто.</summary>
    private static Regex? KnownPattern(Candidate candidate, IReadOnlyCollection<string>? others = null)
    {
        var parts = new List<string>();
        foreach (var token in Regex.Split(string.Join(' ', [candidate.FullName ?? "", .. others ?? []]), @"[^\p{L}'’\-]+").Where(t => t.Trim('\'', '’', '-').Length >= 2).Distinct())
        {
            // Відмінки: від 5 літер — основа без останньої літери й до 4 літер закінчення («Мирослава» → «Мирославою»).
            var bare = token.Trim('\'', '’', '-');
            parts.Add(bare.Length >= 5 ? $"{Regex.Escape(bare[..^1])}\\p{{L}}{{0,4}}"
                : bare.Length == 4 ? $"{Regex.Escape(bare)}\\p{{L}}{{0,3}}" : Regex.Escape(bare));
        }
        if (!string.IsNullOrWhiteSpace(candidate.City)) parts.Add(Regex.Escape(candidate.City.Trim()));
        if (!string.IsNullOrWhiteSpace(candidate.Email)) parts.Add(Regex.Escape(candidate.Email.Trim()));
        foreach (var phone in candidate.Phones.Where(p => !string.IsNullOrWhiteSpace(p)))
        {
            // Той самий номер у будь-якому записі: цифри з довільними розділювачами (останні 9 цифр, без коду країни).
            var digits = new string(phone.Where(char.IsAsciiDigit).ToArray());
            if (digits.Length >= 7) parts.Add(string.Join(@"[\s().\-]{0,3}", digits[^Math.Min(9, digits.Length)..].Select(c => c.ToString())));
        }
        if (parts.Count == 0) return null;
        return new Regex($"(?<![\\p{{L}}\\p{{N}}])(?:{string.Join("|", parts.OrderByDescending(p => p.Length))})(?![\\p{{L}}\\p{{N}}])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    }
}
