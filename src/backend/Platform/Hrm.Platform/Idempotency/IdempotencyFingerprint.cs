using System.Text;
using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.Platform.Idempotency;

/// <summary>
/// Відбиток запиту для <c>request_hash</c> (ADR-0019, п. 3): HMAC-SHA256 методу, шаблону маршруту, значень маршруту, рядка
/// запиту й тіла. Тіло містить ПД, тому простий SHA-256 не годиться: його коротку форму можна підібрати. Порядок полів JSON
/// не впливає на відбиток (ключі об'єктів сортуються), інше значення поля — впливає.
/// </summary>
public static class IdempotencyFingerprint
{
    public static string Compute(
        IFieldProtector protector, string method, string routeTemplate, IEnumerable<KeyValuePair<string, string?>> routeValues,
        IEnumerable<KeyValuePair<string, string?>> query, JsonNode? body)
    {
        var sb = new StringBuilder();
        sb.Append(method.ToUpperInvariant()).Append('\n').Append(routeTemplate).Append('\n');
        Pairs(sb, routeValues);
        sb.Append('\n');
        Pairs(sb, query);
        sb.Append('\n');
        if (body is not null) Canonical(sb, body);
        return protector.BlindIndex(BlindIndexPurposes.Idempotency, sb.ToString());
    }

    private static void Pairs(StringBuilder sb, IEnumerable<KeyValuePair<string, string?>> pairs)
    {
        foreach (var (key, value) in pairs.OrderBy(p => p.Key, StringComparer.Ordinal).ThenBy(p => p.Value, StringComparer.Ordinal))
            sb.Append(key.Length).Append(':').Append(key).Append('=').Append(value?.Length ?? -1).Append(':').Append(value).Append(';');
    }

    private static void Canonical(StringBuilder sb, JsonNode node)
    {
        switch (node)
        {
            case JsonObject obj:
                sb.Append('{');
                foreach (var (key, value) in obj.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    sb.Append(key.Length).Append(':').Append(key).Append('=');
                    if (value is null) sb.Append("null"); else Canonical(sb, value);
                    sb.Append(',');
                }
                sb.Append('}');
                break;
            case JsonArray array:
                sb.Append('[');
                foreach (var item in array)
                {
                    if (item is null) sb.Append("null"); else Canonical(sb, item);
                    sb.Append(',');
                }
                sb.Append(']');
                break;
            default:
                sb.Append(node.ToJsonString());
                break;
        }
    }
}
