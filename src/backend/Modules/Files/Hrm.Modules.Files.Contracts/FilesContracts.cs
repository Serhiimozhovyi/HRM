namespace Hrm.Modules.Files.Contracts;

/// <summary>Власник файлу: модуль, тип сутності й її ідентифікатор. Права на файл визначає модуль-власник.</summary>
public sealed record FileOwner(string Module, string Type, Guid Id);

public static class FileScanStatus
{
    public const string Pending = "pending";
    public const string Clean = "clean";
    public const string Infected = "infected";

    /// <summary>Антивірус вимкнено тоглом files.antivirus: файл не перевірявся.</summary>
    public const string Skipped = "skipped";
}

public sealed record StoredFile(Guid Id, string Name, string ContentType, long Size, string Sha256, string ScanStatus);

/// <summary>Вміст файлу для віддачі; потік закриває споживач.</summary>
public sealed record FileContent(Stream Content, string Name, string ContentType, long Size);

public interface IFileStore
{
    /// <summary>
    /// Перевіряє ліміти (Settings: files.max-bytes, files.allowed-extensions), сканує антивірусом (тогл files.antivirus),
    /// кладе вміст у сховище й записує метадані. Виняток AppException: 413 завеликий, 415 тип не дозволено.
    /// </summary>
    Task<StoredFile> Save(FileOwner owner, Stream content, string name, string contentType, CancellationToken ct = default);

    /// <summary>Віддає вміст; файл зі статусом infected не віддається (409). Права перевіряє викликач (IFileAccessPolicy).</summary>
    Task<FileContent> Open(Guid fileId, CancellationToken ct = default);

    Task<IReadOnlyList<StoredFile>> Describe(IReadOnlyCollection<Guid> fileIds, CancellationToken ct = default);

    Task Delete(Guid fileId, CancellationToken ct = default);

    /// <summary>
    /// Передає файли іншому власникові (злиття кандидатів): оновлює owner у метаданих. Відсутні id пропускаються.
    /// Окрема транзакція Files: політика власника має запасний шлях пошуку за id файлу.
    /// </summary>
    Task Reassign(IReadOnlyCollection<Guid> fileIds, FileOwner newOwner, CancellationToken ct = default);
}

/// <summary>
/// Права читання файлу визначає модуль-власник: він реєструє по одній політиці на свій тип власника.
/// Файл без політики власника недоступний (404).
/// </summary>
public interface IFileAccessPolicy
{
    string OwnerModule { get; }
    string OwnerType { get; }

    /// <summary>
    /// true, якщо поточний користувач бачить власника файлу (з урахуванням дозволів, тоглів і області видимості).
    /// <paramref name="fileId"/> дозволяє модулю знайти актуального власника, якщо owner у Files ще не оновлено (злиття).
    /// </summary>
    Task<bool> CanRead(Guid ownerId, Guid fileId, CancellationToken ct = default);
}

/// <summary>
/// Правила завантаження для модуля-власника (реєструє власник, по одному на модуль): білий список розширень (перетин із
/// Settings files.allowed-extensions) і обов'язкова антивірусна перевірка. Без правил діють лише загальні ліміти Files.
/// </summary>
public sealed record FileUploadRules(string OwnerModule, IReadOnlySet<string> AllowedExtensions, bool RequireScan)
{
    /// <summary>
    /// Власна межа розміру для власника, що приймає типи поза загальним списком (аудіозаписи): тоді діють лише його розширення й ця межа.
    /// Більше за <see cref="FileScanLimits.MaxBytes"/> антивірус не перевірить, тож такий файл не прийметься.
    /// </summary>
    public long? OwnMaxBytes { get; init; }
}

/// <summary>Скільки приймає ClamAV за один файл.</summary>
public static class FileScanLimits
{
    public const long MaxBytes = 64L * 1024 * 1024;
}

/// <summary>
/// Обмеження хоста: які модулі-власники файлів йому доступні (Files:AllowedOwnerModules). Порожньо — усі (Hrm.Web, Worker).
/// Hrm.Public отримує лише CandidatePortal: чужі файли не читаються, не пишуться й не видаляються навіть за помилки в коді.
/// </summary>
public sealed class FilesHostOptions
{
    public const string Section = "Files";

    public string[] AllowedOwnerModules { get; set; } = [];
}

/// <summary>
/// Витяг тексту з файлу на льоту (PDF, DOCX); результат не зберігається. Інші типи, скани без текстового шару й пошкоджені
/// файли → null (викликач віддає сам файл). Довжина обмежена.
/// </summary>
public interface IFileTextExtractor
{
    Task<string?> Extract(Stream content, string fileName, string contentType, CancellationToken ct = default);
}
