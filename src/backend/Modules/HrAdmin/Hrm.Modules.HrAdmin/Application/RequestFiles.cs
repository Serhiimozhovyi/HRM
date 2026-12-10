using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.Files.Contracts;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Domain;
using Hrm.Modules.HrAdmin.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.HrAdmin.Application;

/// <summary>Файл запиту читає той, хто бачить сам запит (чужий — недоступний, як і запит).</summary>
internal sealed class HrRequestFileAccessPolicy(HrAdminDbContext db, RequestAccess access, IFeatureToggles toggles) : IFileAccessPolicy
{
    public string OwnerModule => HrAdminFileOwner.Module;
    public string OwnerType => HrAdminFileOwner.Request;

    public async Task<bool> CanRead(Guid ownerId, Guid fileId, CancellationToken ct = default)
    {
        if (!await toggles.IsEnabled(HrAdminFeatureKeys.Module, ct)) return false;
        if (!await db.Files.AsNoTracking().AnyAsync(f => f.RequestId == ownerId && f.FileId == fileId, ct)) return false;
        var s = await access.Scopes(ct);
        return await access.Visible(s).AnyAsync(r => r.Id == ownerId, ct);
    }
}

public sealed record UploadRequestFileCommand(Guid Id, Stream Content, string Name, string ContentType) : ICommand<HrRequestCardDto>;

internal sealed class UploadRequestFileHandler(
    HrAdminDbContext db, RequestAccess access, RequestViews views, IFileStore files, ISettings settings, TimeProvider time)
    : ICommandHandler<UploadRequestFileCommand, HrRequestCardDto>
{
    public async Task<HrRequestCardDto> Handle(UploadRequestFileCommand command, CancellationToken ct)
    {
        var (r, s) = await access.Load(command.Id, ct);
        var kind = FileRules.KindFor(r, s) ?? throw (s.IsInitiator(r) || s.IsHr(r)
            ? new AppException("invalid_status", "Файл зараз додати не можна.", 409) : new ForbiddenException());
        var max = await settings.Get(HrAdminSettings.MaxFiles, HrAdminSettings.DefaultMaxFiles, ct);
        if (await db.Files.CountAsync(f => f.RequestId == r.Id, ct) >= max)
            throw new AppException("too_many_files", $"До запиту можна додати не більше {max} файлів.", 409);

        var stored = await files.Save(new FileOwner(HrAdminFileOwner.Module, HrAdminFileOwner.Request, r.Id), command.Content, command.Name, command.ContentType, ct);
        try
        {
            var now = time.GetUtcNow();
            db.Files.Add(new HrRequestFile(r.Id, stored.Id, kind, s.Me, now));
            db.Events.Add(new HrRequestEvent(r.Id, RequestEventKinds.FileAdded, null, null, s.Me, now, new { kind }));
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            await files.Delete(stored.Id, CancellationToken.None);
            throw;
        }
        return await views.Card(r, s, ct);
    }
}

internal static class FileRules
{
    /// <summary>Вид файлу, який користувач може додати зараз, або null.</summary>
    public static string? KindFor(HrRequest r, RequestScopes s)
    {
        if (s.IsInitiator(r) && (r.IsDraft || (r.IsOpen && r.Awaiting == RequestAwaiting.Initiator))) return RequestFileKinds.Attachment;
        if (s.IsHr(r) && r.Status == HrRequestStatuses.Approved && s.CanHandle(r)) return RequestFileKinds.Fulfilment;
        return null;
    }
}

public sealed record DeleteRequestFileCommand(Guid Id, Guid FileId) : ICommand<HrRequestCardDto>;

internal sealed class DeleteRequestFileHandler(HrAdminDbContext db, RequestAccess access, RequestViews views, IFileStore files, TimeProvider time)
    : ICommandHandler<DeleteRequestFileCommand, HrRequestCardDto>
{
    public async Task<HrRequestCardDto> Handle(DeleteRequestFileCommand command, CancellationToken ct)
    {
        var (r, s) = await access.Load(command.Id, ct);
        var row = await db.Files.FirstOrDefaultAsync(f => f.RequestId == r.Id && f.FileId == command.FileId, ct)
            ?? throw new NotFoundException("file_not_found", "Файл не знайдено.");
        var allowed = FileRules.KindFor(r, s) == row.Kind;
        if (!allowed) throw new ForbiddenException();
        db.Files.Remove(row);
        db.Events.Add(new HrRequestEvent(r.Id, RequestEventKinds.FileRemoved, null, null, s.Me, time.GetUtcNow(), new { kind = row.Kind }));
        await db.SaveChangesAsync(ct);
        await files.Delete(row.FileId, ct);
        return await views.Card(r, s, ct);
    }
}

public sealed record DownloadRequestFileQuery(Guid Id, Guid FileId) : IQuery<FileContent>;

internal sealed class DownloadRequestFileHandler(HrAdminDbContext db, RequestAccess access, IFileStore files, IAccessLog accessLog)
    : IQueryHandler<DownloadRequestFileQuery, FileContent>
{
    public async Task<FileContent> Handle(DownloadRequestFileQuery query, CancellationToken ct)
    {
        var (r, _) = await access.Load(query.Id, ct);
        if (!await db.Files.AsNoTracking().AnyAsync(f => f.RequestId == r.Id && f.FileId == query.FileId, ct))
            throw new NotFoundException("file_not_found", "Файл не знайдено.");
        await accessLog.Record("hr_request_file", query.FileId, AccessActions.Download, ct);
        return await files.Open(query.FileId, ct);
    }
}
