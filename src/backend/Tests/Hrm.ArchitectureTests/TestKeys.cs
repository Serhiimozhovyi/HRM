using Microsoft.AspNetCore.Hosting;

namespace Hrm.ArchitectureTests;

/// <summary>Вигадані ключі лише для тестів: хост без Encryption:* не стартує.</summary>
internal static class TestKeys
{
    public static IWebHostBuilder Apply(IWebHostBuilder builder) => builder
        .UseSetting("Encryption:FieldKey", Convert.ToBase64String(new byte[32].Select((_, i) => (byte)(i + 1)).ToArray()))
        .UseSetting("Encryption:BlindIndexKey", Convert.ToBase64String(new byte[32].Select((_, i) => (byte)(i + 101)).ToArray()));
}
