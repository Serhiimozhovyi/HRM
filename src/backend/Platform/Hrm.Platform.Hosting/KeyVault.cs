using Azure.Extensions.AspNetCore.Configuration.Secrets;
using Azure.Identity;
using Azure.Security.KeyVault.Secrets;
using Microsoft.Extensions.Hosting;

namespace Hrm.Platform.Web;

/// <summary>
/// Секрети Key Vault за ADR-0006: <c>{префікс}Section--Key</c> → <c>Section:Key</c>. Hrm.Web, Worker і Migrator читають
/// <see cref="StaffPrefixes"/> (<c>hrm--</c>, <c>common--</c>); Hrm.Public — лише <see cref="PublicPrefixes"/>
/// (<c>hrm-public--</c>): власний рядок підключення ролі hrm_public, ключі шифрування й ключ S3 з доступом лише до префікса
/// файлів анкети. Секрети з чужими префіксами не завантажуються взагалі.
/// </summary>
public sealed class HrmKeyVaultSecretManager(IReadOnlyList<string> prefixes, IReadOnlyList<string>? excluded = null) : KeyVaultSecretManager
{
    public static readonly IReadOnlyList<string> StaffPrefixes = ["common--", "hrm--"];
    public static readonly IReadOnlyList<string> PublicPrefixes = ["hrm-public--"];

    /// <summary>
    /// Секрети, яких Hrm.Migrator не отримує (ADR-0014): ключі й рядок підключення Psychology. Мігратор працює роллю-власником
    /// і даних psych не розшифровує (LocalSeeder сіє лише психологів і слоти, без шифрованих полів).
    /// </summary>
    public static readonly IReadOnlyList<string> MigratorExcluded = ["hrm--Psychology--", "hrm--ConnectionStrings--HrmPsych"];

    public HrmKeyVaultSecretManager() : this(StaffPrefixes) { }

    private readonly IReadOnlyList<string> _excluded = excluded ?? [];

    public static bool TryMap(string secretName, out string key) => TryMap(secretName, StaffPrefixes, out key);

    public static bool TryMap(string secretName, IReadOnlyList<string> prefixes, out string key)
    {
        foreach (var prefix in prefixes)
        {
            if (secretName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && secretName.Length > prefix.Length)
            {
                key = secretName[prefix.Length..].Replace("--", ConfigurationPath.KeyDelimiter);
                return true;
            }
        }
        key = "";
        return false;
    }

    public override bool Load(SecretProperties secret) =>
        !_excluded.Any(e => secret.Name.StartsWith(e, StringComparison.OrdinalIgnoreCase)) && TryMap(secret.Name, prefixes, out _);

    public override string GetKey(KeyVaultSecret secret) => TryMap(secret.Name, prefixes, out var key) ? key : secret.Name;
}

public static class KeyVaultConfiguration
{
    /// <summary>
    /// Підключає Key Vault, якщо задано KeyVault:Uri. У Local не викликається. <paramref name="prefixes"/> — які секрети
    /// завантажувати (за замовчуванням <see cref="HrmKeyVaultSecretManager.StaffPrefixes"/>).
    /// </summary>
    public static IConfigurationBuilder AddHrmKeyVault(
        this ConfigurationManager configuration, IHostEnvironment env, IReadOnlyList<string>? prefixes = null, IReadOnlyList<string>? excluded = null)
    {
        if (env.IsEnvironment("Local")) return configuration;
        var uri = configuration["KeyVault:Uri"] ?? configuration["KeyVault:VaultUri"];
        if (string.IsNullOrWhiteSpace(uri)) return configuration;
        configuration.AddAzureKeyVault(new Uri(uri), new DefaultAzureCredential(),
            new HrmKeyVaultSecretManager(prefixes ?? HrmKeyVaultSecretManager.StaffPrefixes, excluded));
        return configuration;
    }
}
