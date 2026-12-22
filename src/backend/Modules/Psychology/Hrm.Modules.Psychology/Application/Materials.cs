using Hrm.Modules.Files.Contracts;
using Hrm.Modules.Psychology.Domain;
using Hrm.Modules.Psychology.Infrastructure;
using Hrm.Platform.Domain;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Psychology.Application;

/// <summary><c>Version</c> обов'язкова під час редагування (захист від перезапису чужих змін).</summary>
public sealed record MaterialRequest(string Kind, string TopicCode, string Title, string? Summary, string? Body, string? Link, uint? Version);

public sealed record MaterialDto(
    Guid Id, string Kind, string TopicCode, string Topic, string Title, string? Summary, string? Body, string? Link, string? FileName,
    string Status, DateTimeOffset? PublishedAt, DateTimeOffset? UpdatedAt, uint Version);

public sealed record PublishedMaterialDto(
    Guid Id, string Kind, string TopicCode, string Topic, string Title, string? Summary, string? Body, string? Link, string? FileName, DateTimeOffset? PublishedAt);

public sealed record MaterialFileRequest(Guid MaterialId);

public static class MaterialFileOwner
{
    public const string Module = "Psychology";
    public const string Type = "material";

    /// <summary>Лише безпечні для перегляду документи й зображення. Відео й аудіо додають посиланням: такі файли Files не приймає.</summary>
    public static readonly IReadOnlySet<string> Extensions = new HashSet<string> { "pdf", "docx", "jpg", "png" };
}

/// <summary>
/// Бібліотека матеріалів (БВ-16). Веде будь-який психолог служби; зміни пишуться в <c>psych.access_log</c>. Працівник бачить лише
/// опубліковане, і його читання НЕ фіксується: ні в журналі доступу, ні в аудиті, ні лічильником (BRD: «не показує, хто що читав»).
/// Тому файл віддається власним ендпоінтом, а не спільним <c>getFile</c>, який пише <c>audit.access_log</c> (ADR-0033).
/// </summary>
public sealed class MaterialService(PsychDbContext db, PsychGate gate, PsychAccessLogger log, IFileStore files, TimeProvider time)
{
    public const int MaxRows = 500;

    public async Task<IReadOnlyList<MaterialDto>> List(CancellationToken ct)
    {
        await gate.RequireStaff(ct);
        // Відстежуваний запит: Version — справжній xmin.
        var rows = await db.Materials.OrderByDescending(m => m.CreatedAt).Take(MaxRows).ToListAsync(ct);
        var topics = await Topics(ct);
        return rows.Select(m => ToDto(m, topics)).ToList();
    }

    public async Task<MaterialDto> Create(MaterialRequest request, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var r = await Checked(request, null, ct);
        var m = new Material(r.Kind, r.TopicCode, r.Title, r.Summary, r.Body, r.Link);
        db.Materials.Add(m);
        return await Save(me, m, AccessActions.Create, ct);
    }

    public async Task<MaterialDto> Update(Guid id, MaterialRequest request, CancellationToken ct)
    {
        var (me, m) = await Load(id, ct);
        var r = await Checked(request, m, ct);
        db.Entry(m).Property<uint>("xmin").OriginalValue = request.Version ?? throw PsychErrors.Invalid("Не вказано версію матеріалу. Оновіть сторінку.");
        m.Edit(r.Kind, r.TopicCode, r.Title, r.Summary, r.Body, r.Link);
        return await Save(me, m, AccessActions.Update, ct);
    }

    public async Task<MaterialDto> Publish(Guid id, CancellationToken ct)
    {
        var (me, m) = await Load(id, ct);
        m.Publish(time.GetUtcNow());
        return await Save(me, m, AccessActions.Publish, ct);
    }

    public async Task<MaterialDto> Archive(Guid id, CancellationToken ct)
    {
        var (me, m) = await Load(id, ct);
        m.Archive();
        return await Save(me, m, AccessActions.Archive, ct);
    }

    public async Task<MaterialDto> Upload(Guid id, Stream content, string name, string contentType, CancellationToken ct)
    {
        var (me, m) = await Load(id, ct);
        m.EnsureEditable(); // 409 до запису файлу у сховище
        var stored = await files.Save(new FileOwner(MaterialFileOwner.Module, MaterialFileOwner.Type, id), content, name, contentType, ct);
        Guid? previous;
        MaterialDto dto;
        try
        {
            previous = m.AttachFile(stored.Id, stored.Name);
            dto = await Save(me, m, AccessActions.Update, ct);
        }
        catch
        {
            await files.Delete(stored.Id, CancellationToken.None);
            throw;
        }
        if (previous is { } old) await files.Delete(old, ct);
        return dto;
    }

    public async Task<MaterialDto> RemoveFile(Guid id, CancellationToken ct)
    {
        var (me, m) = await Load(id, ct);
        var previous = m.RemoveFile();
        var dto = await Save(me, m, AccessActions.Update, ct);
        await files.Delete(previous, ct);
        return dto;
    }

    /// <summary>Файл для психолога: у будь-якому стані матеріалу.</summary>
    public async Task<FileContent> OpenForStaff(MaterialFileRequest request, CancellationToken ct)
    {
        await gate.RequireStaff(ct);
        return await Open(db.Materials.Where(m => m.Id == request.MaterialId), ct);
    }

    /// <summary>Опубліковані матеріали для працівника. Навмисно без журналу доступу.</summary>
    public async Task<IReadOnlyList<PublishedMaterialDto>> Published(CancellationToken ct)
    {
        var rows = await db.Materials.AsNoTracking().Where(m => m.Status == MaterialStatuses.Published)
            .OrderByDescending(m => m.PublishedAt).Take(MaxRows).ToListAsync(ct);
        var topics = await Topics(ct);
        return rows.Select(m => new PublishedMaterialDto(m.Id, m.Kind, m.TopicCode, topics[m.TopicCode], m.Title, m.Summary, m.Body, m.Link,
            m.FileName, m.PublishedAt)).ToList();
    }

    /// <summary>Файл опублікованого матеріалу для працівника. Навмисно без журналу доступу.</summary>
    public Task<FileContent> OpenPublished(MaterialFileRequest request, CancellationToken ct) =>
        Open(db.Materials.Where(m => m.Id == request.MaterialId && m.Status == MaterialStatuses.Published), ct);

    private async Task<FileContent> Open(IQueryable<Material> query, CancellationToken ct) =>
        await files.Open(await query.Select(m => m.FileId).FirstOrDefaultAsync(ct) ?? throw PsychErrors.NotFound(), ct);

    private async Task<(Staff Me, Material Material)> Load(Guid id, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        return (me, await db.Materials.FirstOrDefaultAsync(m => m.Id == id, ct) ?? throw PsychErrors.NotFound());
    }

    private async Task<MaterialDto> Save(Staff me, Material m, string action, CancellationToken ct)
    {
        log.Add(me.Kind, action, AccessEntityTypes.Material, [m.Id]);
        await db.SaveChangesAsync(ct);
        return ToDto(m, await Topics(ct));
    }

    private Task<Dictionary<string, string>> Topics(CancellationToken ct) => db.Topics.AsNoTracking().ToDictionaryAsync(t => t.Code, t => t.Title, ct);

    private async Task<MaterialRequest> Checked(MaterialRequest r, Material? current, CancellationToken ct)
    {
        if (!MaterialKinds.IsValid(r.Kind)) throw PsychErrors.Invalid("Невідомий вид матеріалу.");
        var title = Trimmed(r.Title, Material.MaxTitle, "Назва") ?? throw PsychErrors.Invalid("Вкажіть назву матеріалу.");
        var link = Trimmed(r.Link, Material.MaxLink, "Посилання");
        if (link is not null && !(Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps))
            throw PsychErrors.Invalid("Посилання має починатися з https://.");
        var topic = await db.Topics.AsNoTracking().FirstOrDefaultAsync(t => t.Code == r.TopicCode, ct)
            ?? throw new AppException("topic_unknown", "Невідома тематика.", StatusCodes.Status400BadRequest);
        if (!topic.Active && current?.TopicCode != topic.Code) throw new AppException("topic_inactive", "Тематика більше не використовується.");
        return new(r.Kind, topic.Code, title, Trimmed(r.Summary, Material.MaxSummary, "Короткий опис"), Trimmed(r.Body, Material.MaxBody, "Текст"), link, r.Version);
    }

    private static string? Trimmed(string? value, int max, string field)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        return text.Length <= max ? text : throw PsychErrors.Invalid($"{field}: до {max} символів.");
    }

    private MaterialDto ToDto(Material m, Dictionary<string, string> topics) =>
        new(m.Id, m.Kind, m.TopicCode, topics[m.TopicCode], m.Title, m.Summary, m.Body, m.Link, m.FileName, m.Status, m.PublishedAt,
            m.UpdatedAt ?? m.CreatedAt, db.Entry(m).Property<uint>("xmin").CurrentValue);
}
