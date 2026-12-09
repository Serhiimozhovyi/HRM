using Microsoft.Extensions.Configuration.Json;

namespace Hrm.Platform.Configuration;

/// <summary>
/// Значення, які можна змінити лише PR з рев'ю в <c>Hrm.Configuration</c>: читаються тільки з JSON-файлів конфігурації
/// (<see cref="JsonConfigurationProvider"/>). Змінні середовища, аргументи командного рядка, Key Vault і in-memory джерела
/// їх не задають і не перекривають. Так влаштовані юридичний замок AI (<c>AiTasks:CandidatePersonalData</c>) і перші
/// головні психологи (<c>Psychology:BootstrapLeads</c>).
/// </summary>
public static class ReviewedConfiguration
{
    /// <summary>Значення ключа з останнього JSON-файлу, що його задає; null — жоден файл не задає.</summary>
    public static string? Get(IConfiguration configuration, string key)
    {
        string? value = null;
        foreach (var provider in Files(configuration))
            if (provider.TryGet(key, out var v)) value = v;
        return value;
    }

    /// <summary>
    /// Масив (<c>Section:0</c>, <c>Section:1</c>, …) лише з JSON-файлів; пізніший файл перекриває елементи з тим самим індексом,
    /// як у звичайній конфігурації. Порожні значення відкидаються.
    /// </summary>
    public static IReadOnlyList<string> GetArray(IConfiguration configuration, string section)
    {
        var items = new SortedDictionary<int, string>();
        foreach (var provider in Files(configuration))
            foreach (var child in provider.GetChildKeys([], section).Distinct())
                if (int.TryParse(child, out var index) && provider.TryGet($"{section}:{child}", out var v) && v is not null)
                    items[index] = v;
        return items.Values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim()).Distinct().ToList();
    }

    private static IEnumerable<JsonConfigurationProvider> Files(IConfiguration configuration) =>
        configuration is IConfigurationRoot root ? root.Providers.OfType<JsonConfigurationProvider>() : [];
}
