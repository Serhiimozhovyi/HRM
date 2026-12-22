using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Hrm.Modules.Recruiting.Application;

/// <summary>Тип вакансії за БВ-1.</summary>
public static class VacancyTypes
{
    public const string Permanent = "permanent";
    public const string Temporary = "temporary";
    public const string Maternity = "maternity";
    public const string ReplacementOfMobilized = "replacement_of_mobilized";

    public static readonly IReadOnlyList<string> All = [Permanent, Temporary, Maternity, ReplacementOfMobilized];

    /// <summary>Для цих типів обов'язкова очікувана дата повернення (виходу) працівника.</summary>
    public static bool NeedsReturnDate(string type) => type is Temporary or Maternity or ReplacementOfMobilized;
}

/// <summary>Поля заявки на підбір (jsonb <c>fields</c>): ключі, правила перевірки й публічна вибірка.</summary>
public static class RequisitionFields
{
    public const string Description = "description";
    public const string Responsibilities = "responsibilities";
    public const string Requirements = "requirements";
    public const string Conditions = "conditions";
    public const string JobInstruction = "jobInstruction";
    public const string Competencies = "competencies";
    public const string CorporateCompetencies = "corporateCompetencies";

    /// <summary>Додаткові поля (БВ-2): масив <c>{ label, value, required }</c>; набір задає шаблон заявки.</summary>
    public const string Custom = "custom";
    public const string VacancyType = "vacancyType";
    public const string ExpectedReturnDate = "expectedReturnDate";
    public const string ReservationNeeded = "reservationNeeded";

    /// <summary>
    /// Текстові поля, які можуть бачити рекрутери в картці найму й AI-задачах. Внутрішні поля (причина, оклад, додаткові) — ні.
    /// Текст публікації має власний коротший перелік: інструкція й компетенції в оголошення не йдуть.
    /// </summary>
    public static readonly string[] Public =
        [Description, Responsibilities, Requirements, Conditions, JobInstruction, Competencies, CorporateCompetencies];

    private const int MaxText = 4000;
    private const int MaxInstruction = 20000;
    private const int MaxLines = 50;
    private const int MaxCustom = 20;
    private const int MaxLabel = 200;

    /// <summary>Лише дозволені текстові поля заявки (рядок або масив рядків); решту відкидає.</summary>
    public static JsonElement PublicOnly(string? fieldsJson)
    {
        var result = new JsonObject();
        if (!string.IsNullOrWhiteSpace(fieldsJson) && JsonNode.Parse(fieldsJson) is JsonObject source)
            foreach (var key in Public)
                if (source[key] is JsonValue { } value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text))
                    result[key] = text;
                else if (source[key] is JsonArray array)
                {
                    var lines = new JsonArray();
                    foreach (var item in array)
                        if (item is JsonValue v && v.TryGetValue<string>(out var line) && !string.IsNullOrWhiteSpace(line)) lines.Add(line);
                    if (lines.Count > 0) result[key] = lines;
                }
        using var doc = JsonDocument.Parse(result.ToJsonString());
        return doc.RootElement.Clone();
    }

    /// <summary>Повертає повідомлення про помилки (ключ поля → текст); порожньо, якщо все гаразд.</summary>
    public static IReadOnlyList<(string Field, string Message)> Validate(JsonElement? fields)
    {
        var errors = new List<(string, string)>();
        if (fields is not { ValueKind: JsonValueKind.Object } root) return errors;

        foreach (var (key, title) in new[] { (Description, "Опис"), (Responsibilities, "Обов'язки"), (Requirements, "Вимоги"), (Conditions, "Умови"),
                     (JobInstruction, "Посадова інструкція"), (Competencies, "Компетенції"), (CorporateCompetencies, "Корпоративні компетенції") })
        {
            if (!root.TryGetProperty(key, out var value) || value.ValueKind is JsonValueKind.Null) continue;
            var maxText = key == JobInstruction ? MaxInstruction : MaxText;
            switch (value.ValueKind)
            {
                case JsonValueKind.String:
                    if (value.GetString()!.Length > maxText) errors.Add(($"fields.{key}", $"{title}: не довше {maxText} символів."));
                    break;
                case JsonValueKind.Array:
                    var items = value.EnumerateArray().ToList();
                    if (items.Count > MaxLines || items.Any(i => i.ValueKind != JsonValueKind.String || i.GetString()!.Length > MaxText))
                        errors.Add(($"fields.{key}", $"{title}: до {MaxLines} рядків, кожен не довший за {MaxText} символів."));
                    break;
                default:
                    errors.Add(($"fields.{key}", $"{title}: очікується текст."));
                    break;
            }
        }

        string? type = null;
        if (root.TryGetProperty(VacancyType, out var typeValue) && typeValue.ValueKind != JsonValueKind.Null)
        {
            type = typeValue.ValueKind == JsonValueKind.String ? typeValue.GetString() : null;
            if (type is null || !VacancyTypes.All.Contains(type))
                errors.Add(($"fields.{VacancyType}", "Тип вакансії: permanent, temporary, maternity або replacement_of_mobilized."));
        }

        var hasDate = root.TryGetProperty(ExpectedReturnDate, out var dateValue) && dateValue.ValueKind != JsonValueKind.Null;
        if (hasDate && (dateValue.ValueKind != JsonValueKind.String
            || !DateOnly.TryParseExact(dateValue.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)))
            errors.Add(($"fields.{ExpectedReturnDate}", "Очікувана дата повернення має бути у форматі РРРР-ММ-ДД."));
        else if (!hasDate && type is not null && VacancyTypes.NeedsReturnDate(type))
            errors.Add(($"fields.{ExpectedReturnDate}", "Для тимчасової вакансії, декретної відпустки чи заміщення мобілізованого вкажіть очікувану дату повернення."));

        if (root.TryGetProperty(ReservationNeeded, out var reservation)
            && reservation.ValueKind is not (JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null))
            errors.Add(($"fields.{ReservationNeeded}", "Бронювання: так або ні."));

        if (root.TryGetProperty(Custom, out var custom) && custom.ValueKind != JsonValueKind.Null
            && (custom.ValueKind != JsonValueKind.Array || custom.GetArrayLength() > MaxCustom || custom.EnumerateArray().Any(i => !IsCustomItem(i))))
            errors.Add(($"fields.{Custom}", $"Додаткові поля: до {MaxCustom}, назва обов'язкова (до {MaxLabel} символів), значення — текст до {MaxText} символів."));
        return errors;
    }

    /// <summary>Обов'язкові додаткові поля без значення: чернетку зберігаємо, подати не можна.</summary>
    public static IReadOnlyList<string> MissingRequired(string fieldsJson)
    {
        using var doc = JsonDocument.Parse(fieldsJson);
        if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty(Custom, out var custom)
            || custom.ValueKind != JsonValueKind.Array) return [];
        return custom.EnumerateArray().Where(IsCustomItem)
            .Where(i => i.TryGetProperty("required", out var r) && r.ValueKind == JsonValueKind.True && string.IsNullOrWhiteSpace(Text(i, "value")))
            .Select(i => Text(i, "label")!).ToList();
    }

    private static bool IsCustomItem(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object || Text(item, "label") is not { } label || string.IsNullOrWhiteSpace(label) || label.Length > MaxLabel)
            return false;
        if (item.TryGetProperty("value", out var value) && value.ValueKind is not (JsonValueKind.String or JsonValueKind.Null)) return false;
        if (item.TryGetProperty("required", out var required) && required.ValueKind is not (JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null))
            return false;
        return (Text(item, "value")?.Length ?? 0) <= MaxText;
    }

    private static string? Text(JsonElement item, string key) =>
        item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
