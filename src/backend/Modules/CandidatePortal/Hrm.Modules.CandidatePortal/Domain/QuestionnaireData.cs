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

    /// <summary>
    /// Шифрує поля Protected розділу. Контекст AEAD — id анкети й шлях поля (<see cref="FieldContext"/>): шифротекст,
    /// перенесений в іншу анкету чи інше поле, не розшифровується.
    /// </summary>
    public static JsonObject ProtectSection(TemplateSection section, JsonObject data, IFieldProtector protector, Guid questionnaireId) =>
        Transform(section.Fields, data, section.Id, (v, path) => protector.Protect(v, FieldContext(questionnaireId, path)));

    public static JsonObject RevealSection(TemplateSection section, JsonObject data, IFieldProtector protector, Guid questionnaireId) =>
        Transform(section.Fields, data, section.Id,
            (v, path) => protector.IsProtected(v) ? protector.Unprotect(v, FieldContext(questionnaireId, path)) : v);

    /// <summary>Розшифровує розділи; відсутні розділи пропускаються, як і ті, що не проходять <paramref name="include"/>.</summary>
    public static JsonObject Reveal(
        QuestionnaireTemplate template, JsonObject stored, IFieldProtector protector, Guid questionnaireId, Func<TemplateSection, bool>? include = null)
    {
        var result = new JsonObject();
        foreach (var section in template.Sections)
            if ((include is null || include(section)) && stored[section.Id] is JsonObject data)
                result[section.Id] = RevealSection(section, data, protector, questionnaireId);
        return result;
    }

    /// <summary>Контекст шифрування поля: анкета й шлях без індексу запису списку (<c>family.family.tax_id</c>).</summary>
    public static string FieldContext(Guid questionnaireId, string path) => $"portal.questionnaire:{questionnaireId:N}:{path}";

    private static JsonObject Transform(IReadOnlyList<TemplateField> fields, JsonObject data, string path, Func<string, string, string> convert)
    {
        var result = new JsonObject();
        foreach (var field in fields)
        {
            if (!data.TryGetPropertyValue(field.Key, out var value) || value is null) continue;
            var fieldPath = $"{path}.{field.Key}";
            if (field.Type == FieldType.List && value is JsonArray array)
            {
                var items = new JsonArray();
                foreach (var item in array)
                    items.Add(item is JsonObject o ? Transform(field.Items!, o, fieldPath, convert) : item?.DeepClone());
                result[field.Key] = items;
            }
            else if (field.Protected && value is JsonValue v && v.TryGetValue<string>(out var text))
                result[field.Key] = convert(text, fieldPath);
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
