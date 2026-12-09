using System.Security.Cryptography;
using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.Files.Contracts;
using Hrm.Modules.Files.Domain;
using Hrm.Modules.Files.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.Files.Application;

internal sealed class FileStore(
    FilesDbContext db, IFileStorage storage, IVirusScanner scanner, IFeatureToggles toggles, ISettings settings,
    TimeProvider time, ILogger<FileStore> logger) : IFileStore
{
    public const string MaxBytesKey = "files.max-bytes";
    public const string AllowedExtensionsKey = "files.allowed-extensions";

    public async Task<StoredFile> Save(FileOwner owner, Stream content, string name, string contentType, CancellationToken ct = default)
    {
        var safeName = FileRules.SafeName(name);
        var extension = FileRules.ExtensionOf(safeName);
        var allowed = FileRules.ParseAllowed(await settings.Get(AllowedExtensionsKey, FileRules.DefaultAllowedExtensions, ct));
        if (extension.Length == 0 || !allowed.Contains(extension) || FileRules.ContentTypeFor(extension) is not { } canonicalType)
            throw new AppException("file_type_not_allowed",
                $"Тип файлу не дозволено. Дозволені: {string.Join(", ", allowed.Where(e => e != "jpeg").Order())}.", StatusCodes.Status415UnsupportedMediaType);

        var maxBytes = await settings.Get(MaxBytesKey, FileRules.DefaultMaxBytes, ct);
        await using var buffer = new FileStream(Path.Combine(Path.GetTempPath(), $"hrm-upload-{Guid.NewGuid():N}"),
            FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
        var (size, sha256, head) = await Copy(content, buffer, maxBytes, ct);

        if (size == 0) throw new AppException("file_empty", "Файл порожній.", StatusCodes.Status400BadRequest);
        if (!FileRules.MatchesSignature(extension, head))
            throw new AppException("file_content_mismatch", "Вміст файлу не відповідає його розширенню.", StatusCodes.Status415UnsupportedMediaType);

        if (!FileRules.ContainerIsValid(extension, buffer))
            throw new AppException("file_content_mismatch", "Вміст файлу не відповідає його розширенню.", StatusCodes.Status415UnsupportedMediaType);

        var status = FileScanStatus.Skipped;
        if (await toggles.IsEnabled(FilesModule.AntivirusFeature.Key, ct))
        {
            buffer.Position = 0;
            ScanResult result;
            try { result = await scanner.Scan(buffer, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Антивірус недоступний");
                throw new AppException("file_scan_unavailable", "Не вдалося перевірити файл антивірусом. Спробуйте пізніше.",
                    StatusCodes.Status503ServiceUnavailable);
            }
            status = FileScanStatus.Clean;
            if (result.Infected)
            {
                // Заражений файл не зберігається й не прив'язується до власника.
                logger.LogWarning("Антивірус відхилив файл {Sha256}: {Signature}", sha256, result.Signature);
                throw new AppException("file_infected", "Файл заблоковано антивірусом і не збережено.", StatusCodes.Status422UnprocessableEntity);
            }
        }

        var id = Guid.CreateVersion7();
        var now = time.GetUtcNow();
        var key = $"{owner.Module.ToLowerInvariant()}/{now:yyyy}/{now:MM}/{id:N}";
        buffer.Position = 0;
        await storage.Put(key, buffer, canonicalType, ct);
        try
        {
            db.Files.Add(new FileRecord(id, owner.Module, owner.Type, owner.Id, safeName, canonicalType, size, sha256, key, status));
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            await TryDelete(key);
            throw;
        }
        return new StoredFile(id, safeName, canonicalType, size, sha256, status);
    }

    public async Task<FileContent> Open(Guid fileId, CancellationToken ct = default)
    {
        var record = await db.Files.AsNoTracking().FirstOrDefaultAsync(f => f.Id == fileId, ct)
            ?? throw new NotFoundException("file_not_found", "Файл не знайдено.");
        if (record.ScanStatus == FileScanStatus.Infected)
            throw new AppException("file_infected", "Файл заблоковано антивірусом.", StatusCodes.Status409Conflict);
        return new FileContent(await storage.Open(record.StorageKey, ct), record.Name, record.ContentType, record.Size);
    }

    public async Task<IReadOnlyList<StoredFile>> Describe(IReadOnlyCollection<Guid> fileIds, CancellationToken ct = default) =>
        (await db.Files.AsNoTracking().Where(f => fileIds.Contains(f.Id)).ToListAsync(ct))
        .Select(f => new StoredFile(f.Id, f.Name, f.ContentType, f.Size, f.Sha256, f.ScanStatus)).ToList();

    public async Task Delete(Guid fileId, CancellationToken ct = default)
    {
        var record = await db.Files.FirstOrDefaultAsync(f => f.Id == fileId, ct);
        if (record is null) return;
        db.Files.Remove(record);
        await db.SaveChangesAsync(ct);
        await TryDelete(record.StorageKey);
    }

    public async Task Reassign(IReadOnlyCollection<Guid> fileIds, FileOwner newOwner, CancellationToken ct = default)
    {
        if (fileIds.Count == 0) return;
        foreach (var record in await db.Files.Where(f => fileIds.Contains(f.Id)).ToListAsync(ct))
            record.ReassignTo(newOwner.Module, newOwner.Type, newOwner.Id);
        await db.SaveChangesAsync(ct);
    }

    private async Task TryDelete(string key)
    {
        try { await storage.Delete(key, CancellationToken.None); }
        catch (Exception ex) { logger.LogWarning(ex, "Не вдалося прибрати об'єкт сховища {Key}", key); }
    }

    /// <summary>Копіює з лічильником розміру й SHA-256; перевищення ліміту зупиняє читання, не чекаючи кінця потоку.</summary>
    private static async Task<(long Size, string Sha256, byte[] Head)> Copy(Stream source, Stream target, long maxBytes, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var chunk = new byte[81920];
        var head = new byte[16];
        var headLength = 0;
        long size = 0;
        int read;
        while ((read = await source.ReadAsync(chunk, ct)) > 0)
        {
            size += read;
            if (size > maxBytes)
                throw new AppException("file_too_large", $"Файл більший за {maxBytes / (1024 * 1024)} МБ.", StatusCodes.Status413PayloadTooLarge);
            if (headLength < head.Length)
            {
                var take = Math.Min(head.Length - headLength, read);
                Array.Copy(chunk, 0, head, headLength, take);
                headLength += take;
            }
            hash.AppendData(chunk, 0, read);
            await target.WriteAsync(chunk.AsMemory(0, read), ct);
        }
        await target.FlushAsync(ct);
        return (size, Convert.ToHexStringLower(hash.GetHashAndReset()), head[..headLength]);
    }
}

public sealed record GetFileQuery(Guid Id) : IQuery<FileContent>;

internal sealed class GetFileHandler(FilesDbContext db, IEnumerable<IFileAccessPolicy> policies, IFileStore store, IAccessLog accessLog)
    : IQueryHandler<GetFileQuery, FileContent>
{
    public async Task<FileContent> Handle(GetFileQuery query, CancellationToken ct)
    {
        var record = await db.Files.AsNoTracking().FirstOrDefaultAsync(f => f.Id == query.Id, ct);
        // Немає файлу, немає політики власника або власник недоступний — однаково 404.
        var policy = record is null ? null
            : policies.FirstOrDefault(p => p.OwnerModule == record.OwnerModule && p.OwnerType == record.OwnerType);
        if (record is null || policy is null || !await policy.CanRead(record.OwnerId, record.Id, ct))
            throw new NotFoundException("file_not_found", "Файл не знайдено.");
        var content = await store.Open(record.Id, ct);
        try
        {
            await accessLog.Record("File", record.Id, AccessActions.Download, ct);
        }
        catch
        {
            await content.Content.DisposeAsync();
            throw;
        }
        return content;
    }
}
