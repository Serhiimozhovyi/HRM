using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.S3.Util;
using Hrm.Platform.Domain;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Hrm.Modules.Files.Infrastructure;

/// <summary>Порт сховища об'єктів (ADR-0011): диск (Local, тести), S3-сумісне (MinIO, AWS), далі Azure Blob.</summary>
public interface IFileStorage
{
    Task Put(string key, Stream content, string contentType, CancellationToken ct);
    Task<Stream> Open(string key, CancellationToken ct);
    Task Delete(string key, CancellationToken ct);
}

public sealed class DiskStorageOptions
{
    /// <summary>Каталог зберігання (обов'язковий): диск дозволено лише в Local і тестах.</summary>
    public string? Root { get; set; }
}

/// <summary>Правила запуску з дисковим сховищем: лише Local/Test(ing) і лише з явно заданим Root.</summary>
public static class DiskStoragePolicy
{
    private static readonly string[] AllowedEnvironments = ["Local", "Test", "Testing"];

    /// <summary>Нормалізований абсолютний корінь без кінцевого роздільника; інакше InvalidOperationException.</summary>
    public static string Validate(string? root, string environmentName)
    {
        if (!AllowedEnvironments.Contains(environmentName, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"Files:Storage=Disk дозволено лише в середовищах Local і Testing, поточне — {environmentName}. Налаштуйте Files:Storage=S3.");
        return NormalizeRoot(root);
    }

    /// <summary>Абсолютний корінь без кінцевого роздільника; порожній Root — помилка.</summary>
    public static string NormalizeRoot(string? root)
    {
        if (string.IsNullOrWhiteSpace(root))
            throw new InvalidOperationException("Files:Storage=Disk потребує явно заданого Files:Disk:Root.");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(root.Trim()));
    }

    /// <summary>Створює каталог; на Unix — з правами 0700 (лише власник).</summary>
    public static void EnsureDirectory(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
            return;
        }
        // Режим застосовується лише до останнього каталогу ланцюжка, тому відсутні предки створюються по одному.
        var missing = new Stack<string>();
        for (var dir = path; !string.IsNullOrEmpty(dir) && !Directory.Exists(dir); dir = Path.GetDirectoryName(dir))
            missing.Push(dir);
        foreach (var dir in missing)
            Directory.CreateDirectory(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}

/// <summary>Зупиняє запуск, якщо дискове сховище налаштовано неприпустимо (див. <see cref="DiskStoragePolicy"/>).</summary>
public sealed class DiskStorageStartupCheck(IOptions<DiskStorageOptions> options, IHostEnvironment environment) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        DiskStoragePolicy.EnsureDirectory(DiskStoragePolicy.Validate(options.Value.Root, environment.EnvironmentName));
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

public sealed class S3StorageOptions
{
    /// <summary>Адреса S3-сумісного сервісу (для MinIO, напр. http://localhost:9000); порожньо — AWS за Region.</summary>
    public string? ServiceUrl { get; set; }
    public string? Region { get; set; }
    public string? AccessKey { get; set; }
    public string? SecretKey { get; set; }
    public string Bucket { get; set; } = "hrm-files";
    public bool ForcePathStyle { get; set; } = true;

    /// <summary>
    /// Створювати бакет, якщо його немає (Hrm.Web, Local). Hrm.Public вимикає: його ключ має доступ лише до об'єктів
    /// префікса анкети, а не до операцій з бакетом.
    /// </summary>
    public bool CreateBucket { get; set; } = true;
}

public sealed class DiskFileStorage(IOptions<DiskStorageOptions> options) : IFileStorage
{
    // Середовище перевіряє DiskStorageStartupCheck при старті; тут — лише нормалізація кореня.
    private readonly string _root = DiskStoragePolicy.NormalizeRoot(options.Value.Root);

    public async Task Put(string key, Stream content, string contentType, CancellationToken ct)
    {
        var path = PathOf(key);
        DiskStoragePolicy.EnsureDirectory(Path.GetDirectoryName(path)!);
        await using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await content.CopyToAsync(target, ct);
    }

    public Task<Stream> Open(string key, CancellationToken ct)
    {
        var path = PathOf(key);
        if (!File.Exists(path)) throw new NotFoundException("file_content_missing", "Вміст файлу не знайдено у сховищі.");
        return Task.FromResult<Stream>(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true));
    }

    public Task Delete(string key, CancellationToken ct)
    {
        var path = PathOf(key);
        if (File.Exists(path)) File.Delete(path);
        return Task.CompletedTask;
    }

    /// <summary>Ключі генерує лише код; перевірка шляху — захист від виходу за межі кореня.</summary>
    private string PathOf(string key)
    {
        var path = Path.GetFullPath(Path.Combine(_root, key));
        if (!path.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidOperationException("Некоректний ключ сховища.");
        return path;
    }
}

public sealed class S3FileStorage : IFileStorage, IDisposable
{
    private readonly AmazonS3Client _client;
    private readonly string _bucket;
    private readonly bool _createBucket;
    private readonly SemaphoreSlim _bucketGate = new(1, 1);
    private bool _bucketReady;

    public S3FileStorage(IOptions<S3StorageOptions> options)
    {
        var o = options.Value;
        var config = new AmazonS3Config
        {
            ForcePathStyle = o.ForcePathStyle,
            // MinIO та інші S3-сумісні сервіси не завжди підтримують контрольні суми нового зразка.
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED
        };
        if (!string.IsNullOrWhiteSpace(o.ServiceUrl)) config.ServiceURL = o.ServiceUrl;
        else config.RegionEndpoint = RegionEndpoint.GetBySystemName(o.Region ?? "eu-central-1");
        _bucket = o.Bucket;
        _createBucket = o.CreateBucket;
        _client = string.IsNullOrWhiteSpace(o.AccessKey)
            ? new AmazonS3Client(config)
            : new AmazonS3Client(new BasicAWSCredentials(o.AccessKey, o.SecretKey), config);
    }

    public async Task Put(string key, Stream content, string contentType, CancellationToken ct)
    {
        await EnsureBucket(ct);
        await _client.PutObjectAsync(new PutObjectRequest
        {
            BucketName = _bucket,
            Key = key,
            InputStream = content,
            ContentType = contentType,
            AutoCloseStream = false,
            UseChunkEncoding = false
        }, ct);
    }

    public async Task<Stream> Open(string key, CancellationToken ct)
    {
        try
        {
            var response = await _client.GetObjectAsync(_bucket, key, ct);
            return new S3ObjectStream(response);
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            throw new NotFoundException("file_content_missing", "Вміст файлу не знайдено у сховищі.");
        }
    }

    public Task Delete(string key, CancellationToken ct) => _client.DeleteObjectAsync(_bucket, key, ct);

    private async Task EnsureBucket(CancellationToken ct)
    {
        if (_bucketReady || !_createBucket) return;
        await _bucketGate.WaitAsync(ct);
        try
        {
            if (!await AmazonS3Util.DoesS3BucketExistV2Async(_client, _bucket))
                await _client.PutBucketAsync(new PutBucketRequest { BucketName = _bucket }, ct);
            _bucketReady = true;
        }
        finally { _bucketGate.Release(); }
    }

    public void Dispose() => _client.Dispose();

    /// <summary>Закриття потоку звільняє й HTTP-відповідь S3.</summary>
    private sealed class S3ObjectStream(GetObjectResponse response) : Stream
    {
        private readonly Stream _inner = response.ResponseStream;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => response.ContentLength;
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => _inner.ReadAsync(buffer, ct);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) response.Dispose();
            base.Dispose(disposing);
        }
    }
}
