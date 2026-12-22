using Hrm.Platform.Domain;

namespace Hrm.Modules.Psychology.Domain;

public static class MaterialKinds
{
    public const string Recommendation = "recommendation";
    public const string Exercise = "exercise";
    public const string Memo = "memo";
    public const string Infographic = "infographic";
    public const string Video = "video";
    public const string Audio = "audio";

    public static readonly IReadOnlyList<string> All = [Recommendation, Exercise, Memo, Infographic, Video, Audio];

    public static bool IsValid(string? value) => value is not null && All.Contains(value);
}

public static class MaterialStatuses
{
    public const string Draft = "draft";
    public const string Published = "published";
    public const string Archived = "archived";
}

/// <summary>
/// Матеріал бібліотеки психологічної підтримки (БВ-16): текст, посилання або файл. Це загальнодоступний зміст без персональних
/// даних, тому поля відкриті (не шифруються). Хто читав матеріал, не фіксується ніде (BRD).
/// </summary>
public sealed class Material : Entity
{
    public const int MaxTitle = 200;
    public const int MaxSummary = 500;
    public const int MaxBody = 20000;
    public const int MaxLink = 2000;

    public string Kind { get; private set; } = MaterialKinds.Recommendation;
    public string TopicCode { get; private set; } = "";
    public string Title { get; private set; } = "";
    public string? Summary { get; private set; }
    public string? Body { get; private set; }
    public string? Link { get; private set; }

    /// <summary>Файл у модулі Files (ADR-0033): лише ідентифікатор і копія назви для списків.</summary>
    public Guid? FileId { get; private set; }
    public string? FileName { get; private set; }
    public string Status { get; private set; } = MaterialStatuses.Draft;
    public DateTimeOffset? PublishedAt { get; private set; }

    private Material() { }

    public Material(string kind, string topicCode, string title, string? summary, string? body, string? link) =>
        Set(kind, topicCode, title, summary, body, link);

    public void Edit(string kind, string topicCode, string title, string? summary, string? body, string? link)
    {
        EnsureEditable();
        Set(kind, topicCode, title, summary, body, link);
        EnsureContentIfPublished();
    }

    /// <summary>Повертає id попереднього файлу: його видаляють після збереження.</summary>
    public Guid? AttachFile(Guid fileId, string fileName)
    {
        EnsureEditable();
        var previous = FileId;
        (FileId, FileName) = (fileId, fileName);
        return previous;
    }

    public Guid RemoveFile()
    {
        EnsureEditable();
        var previous = FileId ?? throw new NotFoundException("file_not_found", "Файлу немає.");
        (FileId, FileName) = (null, null);
        EnsureContentIfPublished();
        return previous;
    }

    /// <summary>Публікація чернетки або повернення з архіву.</summary>
    public void Publish(DateTimeOffset now)
    {
        if (Status == MaterialStatuses.Published) throw new AppException("invalid_status", "Матеріал уже опубліковано.", StatusCodes.Status409Conflict);
        if (!HasContent) throw NoContent();
        Status = MaterialStatuses.Published;
        PublishedAt = now;
    }

    public void Archive()
    {
        EnsureEditable();
        Status = MaterialStatuses.Archived;
    }

    private bool HasContent => Body is not null || Link is not null || FileId is not null;

    private void Set(string kind, string topicCode, string title, string? summary, string? body, string? link) =>
        (Kind, TopicCode, Title, Summary, Body, Link) = (kind, topicCode, title, summary, body, link);

    public void EnsureEditable()
    {
        if (Status == MaterialStatuses.Archived)
            throw new AppException("invalid_status", "Матеріал в архіві. Спершу опублікуйте його знову.", StatusCodes.Status409Conflict);
    }

    private void EnsureContentIfPublished()
    {
        if (Status == MaterialStatuses.Published && !HasContent) throw NoContent();
    }

    private static AppException NoContent() => new("material_empty", "Додайте текст, посилання або файл: порожній матеріал не можна показувати працівникам.");
}
