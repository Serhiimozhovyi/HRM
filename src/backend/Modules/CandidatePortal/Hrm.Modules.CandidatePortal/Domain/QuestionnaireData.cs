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

    /// <summary>Поля з <c>SecurityOnly</c> у розділах загального доступу: (розділ, поле).</summary>
    public static IEnumerable<(TemplateSection Section, TemplateField Field)> SecurityFields(QuestionnaireTemplate template) =>
        template.Sections.Where(s => !s.SecurityOnly).SelectMany(s => s.Fields.Where(f => f.SecurityOnly).Select(f => (s, f)));

    /// <summary>Шляхи полів <c>SecurityOnly</c> (<c>personal.criminal_details</c>) — для фільтра позначок виправлень.</summary>
    public static IReadOnlyList<string> SecurityFieldPaths(QuestionnaireTemplate template) =>
        SecurityFields(template).Select(x => $"{x.Section.Id}.{x.Field.Key}").ToList();

    /// <summary>Прибирає з розшифрованих даних поля <c>SecurityOnly</c> (для кадровика, пакета 1С тощо). Змінює <paramref name="data"/>.</summary>
    public static JsonObject StripSecurityFields(QuestionnaireTemplate template, JsonObject data)
    {
        foreach (var (section, field) in SecurityFields(template))
            (data[section.Id] as JsonObject)?.Remove(field.Key);
        return data;
    }

    /// <summary>
    /// Для збереження розділу тим, хто не бачить полів <c>SecurityOnly</c>: надіслане значення цих полів і полів-умов
    /// (<c>RequiredWhen</c>) ігнорується, збережене (<paramref name="before"/>) лишається як було.
    /// </summary>
    public static JsonNode KeepSecurityFields(TemplateSection section, JsonNode submitted, JsonObject before)
    {
        if (submitted is not JsonObject data) return submitted;
        // Разом із полем SecurityOnly незмінним лишається й поле-умова (criminal_record): кадровик бачить «так/ні», але не змінює.
        var keys = section.Fields.Where(f => f.SecurityOnly)
            .SelectMany(f => f.RequiredWhen is { Section: null } w ? new[] { f.Key, w.Field } : [f.Key]).Distinct();
        foreach (var field in section.Fields.Where(f => keys.Contains(f.Key)))
        {
            data.Remove(field.Key);
            if (before[field.Key] is { } old) data[field.Key] = old.DeepClone();
        }
        return data;
    }

    /// <summary>
    /// Шифрує значення полів Protected, збережені відкритим текстом (поле стало Protected після запису). Повертає null, якщо
    /// змінювати нічого.
    /// </summary>
    public static JsonObject? ProtectPlaintext(QuestionnaireTemplate template, JsonObject stored, IFieldProtector protector, Guid questionnaireId)
    {
        var changed = false;
        foreach (var section in template.Sections)
            if (stored[section.Id] is JsonObject data)
                stored[section.Id] = Transform(section.Fields, data, section.Id, (v, path) =>
                {
                    if (protector.IsProtected(v)) return v;
                    changed = true;
                    return protector.Protect(v, FieldContext(questionnaireId, path));
                });
        return changed ? stored : null;
    }

    /// <summary>Ключ кореня даних із версіями текстів розділу V на момент підпису (не розділ шаблону: у відповіді не потрапляє).</summary>
    public const string ConsentMetaKey = "consent_meta";

    /// <summary>
    /// Фіксує разом із підписом версії текстів (ознайомлення, повідомлення про наслідки) і час підпису (БВ-Q-7, БВ-Q-9).
    /// Для шаблонів без цих текстів (v1, v2) — лише версія шаблону й час.
    /// </summary>
    public static void StampConsent(JsonObject stored, int templateVersion, DateTimeOffset signedAt)
    {
        var meta = new JsonObject { ["template_version"] = templateVersion, ["signed_at"] = signedAt };
        if (templateVersion >= 3)
        {
            meta["notice_version"] = ConsentTexts.NoticeVersion;
            meta["ack_personal_data_version"] = ConsentTexts.AckPersonalDataVersion;
            meta["ack_internal_rules_version"] = ConsentTexts.AckInternalRulesVersion;
        }
        stored[ConsentMetaKey] = meta;
    }

    public static JsonObject? ConsentMeta(JsonObject stored) => stored[ConsentMetaKey] as JsonObject;

    /// <summary>
    /// «Особовий листок» для кадровика — проєкція розшифрованих даних (без копіювання): лише поля з <c>PersonalSheet</c>,
    /// без розділів і полів <c>SecurityOnly</c> (склад родини — ні, сімейний стан — так; Q-307). Нова структура, вхід не змінюється.
    /// </summary>
    public static JsonObject PersonalSheet(QuestionnaireTemplate template, JsonObject revealed)
    {
        var result = new JsonObject();
        foreach (var section in template.Sections.Where(s => !s.SecurityOnly))
        {
            if (revealed[section.Id] is not JsonObject data) continue;
            var projected = Project(section.Fields.Where(f => !f.SecurityOnly).ToList(), data);
            if (projected.Count > 0) result[section.Id] = projected;
        }
        return result;
    }

    private static JsonObject Project(IReadOnlyList<TemplateField> fields, JsonObject data)
    {
        var result = new JsonObject();
        foreach (var field in fields.Where(f => f.PersonalSheet && !f.SecurityOnly))
        {
            if (data[field.Key] is not { } value) continue;
            if (field.Type == FieldType.List && value is JsonArray array)
            {
                var items = new JsonArray();
                foreach (var item in array.OfType<JsonObject>()) items.Add(Project(field.Items ?? [], item));
                result[field.Key] = items;
            }
            else if (field.Type != FieldType.List)
                result[field.Key] = value.DeepClone();
        }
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
