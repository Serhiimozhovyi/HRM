using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.Modules.CandidatePortal.Domain;

/// <summary>
/// Дані анкети: <c>{ "&lt;розділ&gt;": { "&lt;поле&gt;": значення, … }, … }</c>. Поля шаблону з <c>Protected</c> зберігаються
/// шифротекстом (AES-GCM, версія ключа в значенні); решта — відкритим текстом у jsonb.
/// </summary>
public static class QuestionnaireData
{
    public static JsonObject Parse(string json) => JsonNode.Parse(json) as JsonObject ?? new JsonObject();

    public static JsonObject ProtectSection(TemplateSection section, JsonObject data, IFieldProtector protector) =>
        Transform(section.Fields, data, protector.Protect);

    public static JsonObject RevealSection(TemplateSection section, JsonObject data, IFieldProtector protector) =>
        Transform(section.Fields, data, v => protector.IsProtected(v) ? protector.Unprotect(v) : v);

    /// <summary>Розшифровує всі розділи; відсутні розділи пропускаються.</summary>
    public static JsonObject Reveal(QuestionnaireTemplate template, JsonObject stored, IFieldProtector protector)
    {
        var result = new JsonObject();
        foreach (var section in template.Sections)
            if (stored[section.Id] is JsonObject data)
                result[section.Id] = RevealSection(section, data, protector);
        return result;
    }

    private static JsonObject Transform(IReadOnlyList<TemplateField> fields, JsonObject data, Func<string, string> convert)
    {
        var result = new JsonObject();
        foreach (var field in fields)
        {
            if (!data.TryGetPropertyValue(field.Key, out var value) || value is null) continue;
            if (field.Type == FieldType.List && value is JsonArray array)
            {
                var items = new JsonArray();
                foreach (var item in array)
                    items.Add(item is JsonObject o ? Transform(field.Items!, o, convert) : item?.DeepClone());
                result[field.Key] = items;
            }
            else if (field.Protected && value is JsonValue v && v.TryGetValue<string>(out var text))
                result[field.Key] = convert(text);
            else
                result[field.Key] = value.DeepClone();
        }
        return result;
    }

    /// <summary>Шляхи листків, значення яких відрізняються (для позначок «виправлено кадровиком»).</summary>
    public static IReadOnlyList<string> ChangedPaths(string path, JsonNode? before, JsonNode? after)
    {
        var result = new List<string>();
        Diff(path, before, after, result);
        return result;
    }

    private static void Diff(string path, JsonNode? before, JsonNode? after, List<string> result)
    {
        switch (before, after)
        {
            case (JsonObject b, JsonObject a):
                foreach (var key in b.Select(p => p.Key).Union(a.Select(p => p.Key)))
                    Diff($"{path}.{key}", b[key], a[key], result);
                break;
            case (JsonArray b, JsonArray a):
                for (var i = 0; i < Math.Max(b.Count, a.Count); i++)
                    Diff($"{path}[{i}]", i < b.Count ? b[i] : null, i < a.Count ? a[i] : null, result);
                break;
            default:
                if (!JsonNode.DeepEquals(before, after)) result.Add(path);
                break;
        }
    }
}
