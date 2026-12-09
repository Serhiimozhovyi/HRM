using Azure.Extensions.AspNetCore.Configuration.Secrets;
using Azure.Identity;
using Azure.Security.KeyVault.Secrets;
using Microsoft.Extensions.Hosting;

namespace Hrm.Platform.Web;

/// <summary>Секрети Key Vault за ADR-0006: <c>hrm--Section--Key</c> і <c>common--Section--Key</c> → <c>Section:Key</c>.</summary>
public sealed class HrmKeyVaultSecretManager : KeyVaultSecretManager
{
    private static readonly string[] Prefixes = ["common--", "hrm--"];

    public static bool TryMap(string secretName, out string key)
    {
        foreach (var prefix in Prefixes)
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

    public override bool Load(SecretProperties secret) => TryMap(secret.Name, out _);

    public override string GetKey(KeyVaultSecret secret) => TryMap(secret.Name, out var key) ? key : secret.Name;
}

public static class KeyVaultConfiguration
{
    /// <summary>Підключає Key Vault, якщо задано KeyVault:Uri. У Local не викликається.</summary>
    public static IConfigurationBuilder AddHrmKeyVault(this ConfigurationManager configuration, IHostEnvironment env)
    {
        if (env.IsEnvironment("Local")) return configuration;
        var uri = configuration["KeyVault:Uri"] ?? configuration["KeyVault:VaultUri"];
        if (string.IsNullOrWhiteSpace(uri)) return configuration;
        configuration.AddAzureKeyVault(new Uri(uri), new DefaultAzureCredential(), new HrmKeyVaultSecretManager());
        return configuration;
    }
}
