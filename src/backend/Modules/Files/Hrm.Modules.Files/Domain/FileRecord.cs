using Hrm.Platform.Domain;

namespace Hrm.Modules.Files.Domain;

/// <summary>Метадані файлу; вміст лежить у сховищі за <see cref="StorageKey"/>.</summary>
public sealed class FileRecord : Entity
{
    public string OwnerModule { get; private set; } = "";
    public string OwnerType { get; private set; } = "";
    public Guid OwnerId { get; private set; }
    [Sensitive] public string Name { get; private set; } = "";
    public string ContentType { get; private set; } = "";
    public long Size { get; private set; }
    public string Sha256 { get; private set; } = "";
    public string StorageKey { get; private set; } = "";
    public string ScanStatus { get; private set; } = "";

    private FileRecord() { }

    public FileRecord(Guid id, string ownerModule, string ownerType, Guid ownerId, string name, string contentType,
        long size, string sha256, string storageKey, string scanStatus)
    {
        Id = id;
        OwnerModule = ownerModule;
        OwnerType = ownerType;
        OwnerId = ownerId;
        Name = name;
        ContentType = contentType;
        Size = size;
        Sha256 = sha256;
        StorageKey = storageKey;
        ScanStatus = scanStatus;
    }

    public void ReassignTo(string ownerModule, string ownerType, Guid ownerId)
    {
        OwnerModule = ownerModule;
        OwnerType = ownerType;
        OwnerId = ownerId;
    }
}
