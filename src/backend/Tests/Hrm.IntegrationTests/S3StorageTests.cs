using System.Collections.Concurrent;
using System.Text;
using Hrm.Modules.Files.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Hrm.IntegrationTests;

/// <summary>
/// S3FileStorage проти мінімального S3-сервера в процесі (path-style, як MinIO): MinIO-образ у CI не потрібен.
/// Перевіряє Put/Open/Delete через AWSSDK.S3, автостворення бакета й відсутній об'єкт.
/// </summary>
public class S3StorageTests : IAsyncLifetime
{
    private readonly ConcurrentDictionary<string, byte[]> _objects = new();
    private readonly List<string> _requests = [];
    private WebApplication _server = null!;
    private string _url = "";

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _server = builder.Build();
        _server.Run(async ctx =>
        {
            var path = ctx.Request.Path.Value!.Trim('/');
            lock (_requests) _requests.Add($"{ctx.Request.Method} /{path}");
            var slash = path.IndexOf('/');
            if (slash < 0)
            {
                // Операції з бакетом: HEAD/GET/PUT повертають успіх лише після створення.
                if (ctx.Request.Method == "PUT") { _objects[$"bucket:{path}"] = []; ctx.Response.StatusCode = 200; return; }
                ctx.Response.ContentType = "application/xml";
                if (!_objects.ContainsKey($"bucket:{path}"))
                {
                    ctx.Response.StatusCode = 404;
                    await ctx.Response.WriteAsync("""<?xml version="1.0" encoding="UTF-8"?><Error><Code>NoSuchBucket</Code><Message>no bucket</Message></Error>""");
                    return;
                }
                await ctx.Response.WriteAsync("""<?xml version="1.0" encoding="UTF-8"?><ListBucketResult xmlns="http://s3.amazonaws.com/doc/2006-03-01/"><Name>b</Name><KeyCount>0</KeyCount><MaxKeys>0</MaxKeys><IsTruncated>false</IsTruncated></ListBucketResult>""");
                return;
            }
            switch (ctx.Request.Method)
            {
                case "PUT":
                    using (var ms = new MemoryStream())
                    {
                        await ctx.Request.Body.CopyToAsync(ms);
                        _objects[path] = ms.ToArray();
                    }
                    ctx.Response.Headers.ETag = "\"etag\"";
                    break;
                case "GET" when _objects.TryGetValue(path, out var data):
                    ctx.Response.ContentLength = data.Length;
                    await ctx.Response.Body.WriteAsync(data);
                    break;
                case "GET":
                    ctx.Response.StatusCode = 404;
                    ctx.Response.ContentType = "application/xml";
                    await ctx.Response.WriteAsync("""<?xml version="1.0" encoding="UTF-8"?><Error><Code>NoSuchKey</Code><Message>missing</Message></Error>""");
                    break;
                case "DELETE":
                    _objects.TryRemove(path, out _);
                    ctx.Response.StatusCode = 204;
                    break;
                default:
                    ctx.Response.StatusCode = 405;
                    break;
            }
        });
        await _server.StartAsync();
        _url = _server.Urls.First();
    }

    public async ValueTask DisposeAsync() => await _server.DisposeAsync();

    private S3FileStorage Storage() => new(Options.Create(new S3StorageOptions
    {
        ServiceUrl = _url, AccessKey = "test", SecretKey = "test-secret", Bucket = "hrm-files", ForcePathStyle = true
    }));

    [Fact]
    public async Task Put_open_and_delete_go_through_the_s3_api_and_the_bucket_is_created_on_first_use()
    {
        using var storage = Storage();
        var payload = Encoding.UTF8.GetBytes("%PDF-1.4 вміст файлу");

        await storage.Put("recruiting/2026/12/abc", new MemoryStream(payload), "application/pdf", CancellationToken.None);

        _objects.ContainsKey("bucket:hrm-files").ShouldBeTrue();
        _requests.ShouldContain("PUT /hrm-files");
        _objects["hrm-files/recruiting/2026/12/abc"].ShouldBe(payload);
        await using (var stream = await storage.Open("recruiting/2026/12/abc", CancellationToken.None))
        {
            using var copy = new MemoryStream();
            await stream.CopyToAsync(copy);
            copy.ToArray().ShouldBe(payload);
        }

        await storage.Delete("recruiting/2026/12/abc", CancellationToken.None);
        _objects.ContainsKey("hrm-files/recruiting/2026/12/abc").ShouldBeFalse();
        await Should.ThrowAsync<Hrm.Platform.Domain.NotFoundException>(() => storage.Open("recruiting/2026/12/abc", CancellationToken.None));
    }

    [Fact]
    public async Task Disk_storage_rejects_keys_outside_the_root()
    {
        var root = Path.Combine(Path.GetTempPath(), $"hrm-disk-{Guid.NewGuid():N}");
        var storage = new DiskFileStorage(Options.Create(new DiskStorageOptions { Root = root }));
        try
        {
            await storage.Put("a/b", new MemoryStream([1, 2, 3]), "x", CancellationToken.None);
            await using (var stream = await storage.Open("a/b", CancellationToken.None))
                stream.Length.ShouldBe(3);
            await Should.ThrowAsync<InvalidOperationException>(() => storage.Put("../escape", new MemoryStream([1]), "x", CancellationToken.None));
            await Should.ThrowAsync<Hrm.Platform.Domain.NotFoundException>(() => storage.Open("missing", CancellationToken.None));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
