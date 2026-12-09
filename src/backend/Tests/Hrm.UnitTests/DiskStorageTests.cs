using Hrm.Modules.Files.Infrastructure;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Shouldly;

namespace Hrm.UnitTests;

public class DiskStorageTests
{
    private sealed class Env(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "test";
        public string ContentRootPath { get; set; } = "/";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Astarta_Prod")]
    [InlineData("Astarta_PredProd")]
    [InlineData("Development")]
    public void Disk_storage_is_refused_outside_local_and_testing(string environment) =>
        Should.Throw<InvalidOperationException>(() => DiskStoragePolicy.Validate("/var/hrm", environment));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Disk_storage_requires_an_explicit_root(string? root) =>
        Should.Throw<InvalidOperationException>(() => DiskStoragePolicy.Validate(root, "Local"));

    [Theory]
    [InlineData("Local")]
    [InlineData("Test")]
    [InlineData("Testing")]
    public void Disk_storage_is_allowed_in_local_and_testing_and_the_root_is_normalized(string environment)
    {
        var root = DiskStoragePolicy.Validate("/tmp/hrm-files///", environment);

        root.ShouldBe("/tmp/hrm-files");
        DiskStoragePolicy.Validate("/tmp/a/../hrm-files/", environment).ShouldBe("/tmp/hrm-files");
    }

    [Fact]
    public void Constructor_rejects_an_unsafe_configuration()
    {
        Should.Throw<InvalidOperationException>(() => new DiskFileStorage(Options.Create(new DiskStorageOptions())));
        Should.Throw<InvalidOperationException>(() => new DiskStorageStartupCheck(
            Options.Create(new DiskStorageOptions { Root = "/var/hrm" }), new Env("Production")).StartAsync(default).GetAwaiter().GetResult());
    }

    [Fact]
    public async Task Storage_directories_are_created_for_the_owner_only_on_unix()
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Path.Combine(Path.GetTempPath(), $"hrm-disk-{Guid.NewGuid():N}");
        try
        {
            var storage = new DiskFileStorage(Options.Create(new DiskStorageOptions { Root = root + Path.DirectorySeparatorChar }));
            await storage.Put("recruiting/2026/12/abc", new MemoryStream([1, 2, 3]), "application/pdf", CancellationToken.None);

            var owner = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            File.GetUnixFileMode(root).ShouldBe(owner);
            File.GetUnixFileMode(Path.Combine(root, "recruiting")).ShouldBe(owner);
            File.GetUnixFileMode(Path.Combine(root, "recruiting", "2026", "12")).ShouldBe(owner);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}
