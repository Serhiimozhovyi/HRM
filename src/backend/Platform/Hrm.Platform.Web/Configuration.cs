using Microsoft.Extensions.Hosting;

namespace Hrm.Platform.Web;

public static class HrmConfiguration
{
    /// <summary>Файли appsettings із Hrm.Configuration лежать поруч зі збіркою хоста.</summary>
    public static IConfigurationBuilder AddHrmFiles(this IConfigurationBuilder builder, string environmentName)
    {
        // Файли — найнижчого пріоритету: змінні середовища, аргументи й тестові налаштування їх перекривають.
        var existing = builder.Sources.ToList();
        builder.Sources.Clear();
        builder.AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: false, reloadOnChange: false);
        builder.AddJsonFile(Path.Combine(AppContext.BaseDirectory, $"appsettings.{environmentName}.json"), optional: true, reloadOnChange: false);
        foreach (var source in existing) builder.Sources.Add(source);
        return builder;
    }

    public static bool IsLocalOrDevelopment(this IHostEnvironment env) => env.IsDevelopment() || env.IsEnvironment("Local");
}
