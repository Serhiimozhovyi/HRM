using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Hrm.Modules.CandidatePortal.Domain;

public sealed record ValidationIssue(string Path, string Message);

public sealed record SectionResult(JsonObject Data, IReadOnlyList<ValidationIssue> Issues)
{
    public bool IsValid => Issues.Count == 0;
}

/// <summary>Формати полів шаблону; окремо, щоб перевіряти їх юніт-тестами.</summary>
public static partial class FieldFormats
{
    private static readonly int[] TaxWeights = [-1, 5, 7, 9, 4, 6, 10, 5, 7];

    public static bool TryDate(string value, out DateOnly date) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    /// <summary>РНОКПП: 10 цифр, остання — контрольна ((Σ цифра·вага) mod 11) mod 10 з вагами −1, 5, 7, 9, 4, 6, 10, 5, 7.</summary>
    public static bool IsTaxId(string value)
    {
        if (value.Length != 10 || !value.All(char.IsAsciiDigit)) return false;
        var sum = 0;
        for (var i = 0; i < 9; i++) sum += (value[i] - '0') * TaxWeights[i];
        var control = ((sum % 11) + 11) % 11 % 10;
        return control == value[9] - '0';
    }

    /// <summary>Серія паспорта-книжечки: дві великі літери української абетки.</summary>
    public static bool IsPassportSeries(string value) => PassportSeriesRegex().IsMatch(value);

    /// <summary>Номер: 6 цифр для книжечки, 9 цифр для ID-картки; без вибраного типу — будь-який із двох.</summary>
    public static bool IsPassportNumber(string value, string? passportType) => passportType switch
    {
        "paper" => value.Length == 6 && value.All(char.IsAsciiDigit),
        "id_card" => value.Length == 9 && value.All(char.IsAsciiDigit),
        _ => value.Length is 6 or 9 && value.All(char.IsAsciiDigit)
    };

    public static bool IsEdrpou(string value) => value.Length == 8 && value.All(char.IsAsciiDigit);

    public static bool IsEmail(string value) => value.Length <= 254 && EmailRegex().IsMatch(value);

    public static bool IsPhone(string value)
    {
        if (value.Length > 25 || !value.All(c => char.IsAsciiDigit(c) || c is '+' or ' ' or '(' or ')' or '-')) return false;
        var digits = value.Count(char.IsAsciiDigit);
        return digits is >= 10 and <= 15 && value.LastIndexOf('+') <= 0;
    }

    [GeneratedRegex("^[А-ЩЬЮЯЄІЇҐ]{2}$")]
    private static partial Regex PassportSeriesRegex();

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")]
    private static partial Regex EmailRegex();
}

/// <summary>
/// Перевірка й нормалізація даних за шаблоном (той самий шаблон будує форму на фронті). Чернетка (strict = false)
/// перевіряє лише типи й формати заповнених полів; надсилання (strict = true) — ще й обов'язковість.
/// Невідомі ключі відхиляються, рядки обрізаються, порожні значення прибираються.
/// </summary>
public sealed class QuestionnaireChecker(QuestionnaireTemplate template, DateOnly today)
{
    private const int DefaultTextLength = 200;
    private const int DefaultTextAreaLength = 2000;
    private const int DefaultMaxItems = 20;

    public SectionResult CheckSection(TemplateSection section, JsonNode? input, JsonObject? root, bool strict)
    {
        var issues = new List<ValidationIssue>();
        var cleaned = CheckObject(section.Fields, input, section.Id, root, null, strict, issues);
        return new SectionResult(cleaned, issues);
    }

    /// <summary>Усі розділи (надсилання) + обов'язкові документи.</summary>
    public IReadOnlyList<ValidationIssue> CheckAll(JsonObject root, ISet<string> documentKinds)
    {
        var issues = new List<ValidationIssue>();
        foreach (var section in template.Sections)
        {
            issues.AddRange(CheckSection(section, root[section.Id], root, strict: true).Issues);
            foreach (var kind in section.Documents ?? [])
                if (IsRequired(kind.Required, kind.RequiredWhen, null, section.Id, root) && !documentKinds.Contains(kind.Code))
                    issues.Add(new ValidationIssue($"{section.Id}.{kind.Code}", $"Додайте документ: {kind.Label}."));
        }
        return issues;
    }

    private JsonObject CheckObject(
        IReadOnlyList<TemplateField> fields, JsonNode? input, string path, JsonObject? root, JsonObject? sibling, bool strict,
        List<ValidationIssue> issues)
    {
        var result = new JsonObject();
        if (input is not null and not JsonObject)
        {
            issues.Add(new ValidationIssue(path, "Очікується об'єкт."));
            return result;
        }
        var obj = input as JsonObject ?? new JsonObject();

        foreach (var (key, _) in obj)
            if (fields.All(f => f.Key != key))
                issues.Add(new ValidationIssue($"{path}.{key}", "Невідоме поле."));

        // Спочатку нормалізуємо значення, потім перевіряємо залежності (RequiredWhen, формати з урахуванням сусідніх полів).
        foreach (var field in fields)
        {
            var fieldPath = $"{path}.{field.Key}";
            obj.TryGetPropertyValue(field.Key, out var raw);
            var value = field.Type == FieldType.List
                ? CheckList(field, raw, fieldPath, root, strict, issues)
                : Normalize(field, raw, fieldPath, issues);
            if (value is not null) result[field.Key] = value;
        }

        foreach (var field in fields)
        {
            var fieldPath = $"{path}.{field.Key}";
            var present = result.ContainsKey(field.Key);
            if (strict && !present && IsRequired(field.Required, field.RequiredWhen, result, path.Split('.')[0], root, sibling))
                issues.Add(new ValidationIssue(fieldPath, $"Заповніть поле «{field.Label}»."));
            if (present && field.Type == FieldType.Checkbox && field.Required && strict && result[field.Key]!.GetValue<bool>() is false)
                issues.Add(new ValidationIssue(fieldPath, $"Потрібне підтвердження: «{field.Label}»."));
            if (present && field.ConflictsWith is { } other && result[field.Key] is JsonValue on && on.GetValue<bool>() && result.ContainsKey(other))
                issues.Add(new ValidationIssue(fieldPath, $"Або позначте «{field.Label}», або заповніть «{fields.First(f => f.Key == other).Label}»."));
            if (strict && present && field.RequiresFlag is { } flagKey && !(result[flagKey] is JsonValue f && f.TryGetValue<bool>(out var set) && set))
                issues.Add(new ValidationIssue(fieldPath, $"Позначте «{fields.First(x => x.Key == flagKey).Label}» або приберіть текст із поля «{field.Label}»."));
            if (present && field.Type is not (FieldType.List or FieldType.Checkbox) && field.Format is { } format)
                CheckFormat(field, format, result[field.Key]!.GetValue<string>(), result, fieldPath, issues);
        }
        return result;
    }

    private JsonNode? Normalize(TemplateField field, JsonNode? raw, string path, List<ValidationIssue> issues)
    {
        if (raw is null) return null;
        if (field.Type == FieldType.Checkbox)
        {
            if (raw is JsonValue b && b.TryGetValue<bool>(out var flag)) return JsonValue.Create(flag);
            issues.Add(new ValidationIssue(path, "Очікується так або ні."));
            return null;
        }
        if (raw is not JsonValue v || !v.TryGetValue<string>(out var text))
        {
            issues.Add(new ValidationIssue(path, "Очікується текстове значення."));
            return null;
        }
        text = text.Trim();
        if (text.Length == 0) return null;
        var max = field.MaxLength > 0 ? field.MaxLength : field.Type == FieldType.TextArea ? DefaultTextAreaLength : DefaultTextLength;
        if (text.Length > max)
        {
            issues.Add(new ValidationIssue(path, $"Не довше {max} символів."));
            return null;
        }
        if (text.Any(c => char.IsControl(c) && !(field.Type == FieldType.TextArea && c is '\n' or '\r')))
        {
            issues.Add(new ValidationIssue(path, "Недопустимі керівні символи."));
            return null;
        }
        switch (field.Type)
        {
            case FieldType.Date when !FieldFormats.TryDate(text, out _):
                issues.Add(new ValidationIssue(path, "Дата має вигляд рррр-мм-дд."));
                return null;
            case FieldType.Email when !FieldFormats.IsEmail(text):
                issues.Add(new ValidationIssue(path, "Некоректна адреса електронної пошти."));
                return null;
            case FieldType.Phone when !FieldFormats.IsPhone(text):
                issues.Add(new ValidationIssue(path, "Некоректний номер телефону."));
                return null;
            case FieldType.Select when field.Options is { } options && options.All(o => o.Value != text):
                issues.Add(new ValidationIssue(path, "Оберіть значення зі списку."));
                return null;
        }
        return JsonValue.Create(text);
    }

    private JsonNode? CheckList(TemplateField field, JsonNode? raw, string path, JsonObject? root, bool strict, List<ValidationIssue> issues)
    {
        if (raw is null) return strict && field.Required && field.MinItems > 0
            ? Fail(issues, path, $"Додайте щонайменше {field.MinItems} запис(ів): «{field.Label}».")
            : null;
        if (raw is not JsonArray array)
        {
            issues.Add(new ValidationIssue(path, "Очікується список."));
            return null;
        }
        var max = field.MaxItems > 0 ? field.MaxItems : DefaultMaxItems;
        if (array.Count > max)
        {
            issues.Add(new ValidationIssue(path, $"Не більше {max} записів."));
            return null;
        }
        var result = new JsonArray();
        for (var i = 0; i < array.Count; i++)
        {
            var item = CheckObject(field.Items!, array[i], $"{path}[{i}]", root, null, strict, issues);
            if (item.Count > 0) result.Add(item);
        }
        if (strict && result.Count < field.MinItems)
            issues.Add(new ValidationIssue(path, $"Додайте щонайменше {field.MinItems} запис(ів): «{field.Label}»."));
        return result.Count == 0 ? null : result;
    }

    private static JsonNode? Fail(List<ValidationIssue> issues, string path, string message)
    {
        issues.Add(new ValidationIssue(path, message));
        return null;
    }

    private void CheckFormat(TemplateField field, string format, string value, JsonObject siblings, string path, List<ValidationIssue> issues)
    {
        var ok = format switch
        {
            "tax_id" => FieldFormats.IsTaxId(value),
            "passport_series" => FieldFormats.IsPassportSeries(value),
            "passport_number" => FieldFormats.IsPassportNumber(value, siblings["passport_type"]?.GetValue<string>()),
            "edrpou" => FieldFormats.IsEdrpou(value),
            "year" => value.Length == 4 && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var y) && y >= 1900 && y <= today.Year,
            "past_date" => FieldFormats.TryDate(value, out var d) && d <= today,
            "birth_date" => FieldFormats.TryDate(value, out var b) && b <= today.AddYears(-14) && b >= today.AddYears(-100),
            _ => true
        };
        if (ok) return;
        issues.Add(new ValidationIssue(path, format switch
        {
            "tax_id" => "Некоректний РНОКПП: 10 цифр із вірною контрольною цифрою.",
            "passport_series" => "Серія: дві великі літери українською.",
            "passport_number" => "Номер: 6 цифр для паспорта-книжечки або 9 цифр для ID-картки.",
            "edrpou" => "ЄДРПОУ: 8 цифр.",
            "birth_date" => "Некоректна дата народження.",
            "year" => "Рік: чотири цифри, не пізніше поточного.",
            _ => "Дата не може бути в майбутньому."
        }));
    }

    private static bool IsRequired(bool required, RequiredWhen? when, JsonObject? local, string sectionId, JsonObject? root, JsonObject? sibling = null)
    {
        if (required) return true;
        if (when is null) return false;
        var source = when.Section is null || when.Section == sectionId ? local : root?[when.Section] as JsonObject;
        return source?[when.Field] is JsonValue v && v.TryGetValue<string>(out var s) && s == when.Value;
    }

    public QuestionnaireTemplate Template => template;
}
