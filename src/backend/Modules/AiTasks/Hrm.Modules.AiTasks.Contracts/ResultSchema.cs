using System.Collections;
using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;

namespace Hrm.Modules.AiTasks.Contracts;

/// <summary>
/// Одне джерело правди для результату: C#-запис з атрибутами <c>[MaxLength]</c>/<c>[MinLength]</c>/<c>[Range]</c> дає JSON Schema
/// (для агента) і ту саму перевірку (для сервера). Сторонній валідатор схем не потрібен (ADR-0012).
/// </summary>
public static class AiResultSchema
{
    public static JsonNode For(Type resultType) =>
        JsonSchemaExporter.GetJsonSchemaAsNode(AiResultJson.Strict, resultType, new JsonSchemaExporterOptions
        {
            TreatNullObliviousAsNonNullable = true,
            TransformSchemaNode = (ctx, node) =>
            {
                if (node is not JsonObject obj) return node;
                var provider = ctx.PropertyInfo?.AttributeProvider;
                if (provider is null) return node;
                var attrs = provider.GetCustomAttributes(true);
                var type = obj["type"]?.ToString() ?? "";
                foreach (var attr in attrs)
                    switch (attr)
                    {
                        case MaxLengthAttribute max:
                            obj[type.Contains("array") ? "maxItems" : "maxLength"] = max.Length;
                            break;
                        case MinLengthAttribute min:
                            obj[type.Contains("array") ? "minItems" : "minLength"] = min.Length;
                            break;
                        case RangeAttribute range:
                            obj["minimum"] = JsonValue.Create(Convert.ToDouble(range.Minimum));
                            obj["maximum"] = JsonValue.Create(Convert.ToDouble(range.Maximum));
                            break;
                    }
                return node;
            }
        });

    /// <summary>Строгий розбір: зайві й відсутні поля, неправильні типи → перелік помилок українською.</summary>
    public static (object? Value, IReadOnlyList<string> Errors) Parse(JsonElement json, Type resultType)
    {
        try
        {
            var value = json.Deserialize(resultType, AiResultJson.Strict);
            return value is null ? (null, ["Результат порожній."]) : (value, Validate(value));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NotSupportedException or ArgumentException)
        {
            return (null, [$"Результат не відповідає схемі: {Short(ex.Message)}"]);
        }
    }

    private static string Short(string message) => message.Length > 300 ? message[..300] : message;

    /// <summary>Перевіряє атрибути обмежень рекурсивно (довжини рядків і масивів, діапазони чисел).</summary>
    public static IReadOnlyList<string> Validate(object value)
    {
        var errors = new List<string>();
        Walk(value, "", errors, 0);
        return errors;
    }

    private static void Walk(object? value, string path, List<string> errors, int depth)
    {
        if (value is null || depth > 8 || errors.Count > 50) return;
        var type = value.GetType();
        if (value is string || type.IsPrimitive || type.IsEnum) return;
        if (value is IEnumerable items)
        {
            var i = 0;
            foreach (var item in items)
            {
                // null-елемент списку (["a", null]) анотації nullable не ловлять: відхиляємо тут, інакше перевірки впадуть з NRE.
                if (item is null) errors.Add($"{(path.Length == 0 ? "" : path)}[{i}]: порожній елемент (null) недопустимий.");
                else Walk(item, $"{path}[{i}]", errors, depth + 1);
                i++;
            }
            return;
        }
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var child = property.GetValue(value);
            var name = path.Length == 0 ? Camel(property.Name) : $"{path}.{Camel(property.Name)}";
            foreach (var attr in property.GetCustomAttributes())
                switch (attr)
                {
                    case MaxLengthAttribute max when Length(child) is { } len && len > max.Length:
                        errors.Add($"{name}: не більше {max.Length} {(child is string ? "символів" : "елементів")}.");
                        break;
                    case MinLengthAttribute min when Length(child) is { } len && len < min.Length:
                        errors.Add($"{name}: не менше {min.Length} {(child is string ? "символів" : "елементів")}.");
                        break;
                    case RangeAttribute range when child is IComparable number
                        && (number.CompareTo(Convert.ChangeType(range.Minimum, child.GetType())) < 0
                            || number.CompareTo(Convert.ChangeType(range.Maximum, child.GetType())) > 0):
                        errors.Add($"{name}: значення поза діапазоном {range.Minimum}–{range.Maximum}.");
                        break;
                }
            Walk(child, name, errors, depth + 1);
        }
    }

    private static int? Length(object? value) => value switch
    {
        string s => s.Length,
        ICollection c => c.Count,
        _ => null
    };

    private static string Camel(string name) => JsonNamingPolicy.CamelCase.ConvertName(name);

    /// <summary>Прибирає керівні символи (крім переносу рядка й табуляції) з усіх рядків JSON на місці: UI показує текст як є.</summary>
    public static void Sanitize(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var key in o.Select(p => p.Key).ToList())
                    if (o[key] is JsonValue v && v.TryGetValue<string>(out var s)) o[key] = Clean(s);
                    else Sanitize(o[key]);
                break;
            case JsonArray a:
                for (var i = 0; i < a.Count; i++)
                    if (a[i] is JsonValue v && v.TryGetValue<string>(out var s)) a[i] = Clean(s);
                    else Sanitize(a[i]);
                break;
        }
    }

    private static string Clean(string s) => new(s.Where(c => !char.IsControl(c) || c is '\n' or '\t').ToArray());
}
