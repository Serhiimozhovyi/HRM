using System.Text.Json;
using System.Text.Json.Nodes;

namespace Hrm.Platform.Persistence;

public sealed record FieldChange(string Name, object? Old, object? New, bool Sensitive);

public static class AuditDiff
{
    /// <summary>Лише змінені поля; значення [Sensitive] полів не потрапляють у результат.</summary>
    public static string Build(IEnumerable<FieldChange> fields)
    {
        var root = new JsonObject();
        foreach (var f in fields)
        {
            if (Equals(f.Old, f.New)) continue;
            root[f.Name] = f.Sensitive
                ? new JsonObject { ["masked"] = true }
                : new JsonObject
                {
                    ["old"] = Node(f.Old),
                    ["new"] = Node(f.New)
                };
        }
        return root.ToJsonString();
    }

    /// <summary>Лише назви змінених полів: { "поле": { "changed": true } }; значень немає взагалі (модуль Psychology).</summary>
    public static string BuildNames(IEnumerable<FieldChange> fields)
    {
        var root = new JsonObject();
        foreach (var f in fields)
            if (!Equals(f.Old, f.New)) root[f.Name] = new JsonObject { ["changed"] = true };
        return root.ToJsonString();
    }

    private static JsonNode? Node(object? value) => value switch
    {
        null => null,
        Enum e => JsonValue.Create(e.ToString()),
        _ => JsonSerializer.SerializeToNode(value, value.GetType())
    };
}
