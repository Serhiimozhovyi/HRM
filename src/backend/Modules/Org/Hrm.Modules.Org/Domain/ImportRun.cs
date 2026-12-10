using Hrm.Platform.Domain;

namespace Hrm.Modules.Org.Domain;

/// <summary>
/// Запис про імпорт оргструктури: пишеться в тій самій транзакції, що й подія <c>OrgImported</c>. Для шапки кабінету керівника
/// («Оргструктура з імпорту від …»).
/// </summary>
public sealed class ImportRun : Entity
{
    public string Source { get; private set; } = "";
    public DateTimeOffset StartedAt { get; private set; }
    public DateTimeOffset? FinishedAt { get; private set; }
    public int Processed { get; private set; }
    public int Failed { get; private set; }

    private ImportRun() { }

    public ImportRun(Guid id, string source, DateTimeOffset startedAt, DateTimeOffset finishedAt, int processed, int failed)
    {
        Id = id;
        Source = source;
        StartedAt = startedAt;
        FinishedAt = finishedAt;
        Processed = processed;
        Failed = failed;
    }
}
