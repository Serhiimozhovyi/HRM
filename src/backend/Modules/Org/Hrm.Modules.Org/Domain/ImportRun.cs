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

    /// <summary>Набір даних: <see cref="Datasets.Structure"/> (оргструктура) чи <see cref="Datasets.Absences"/>; давність показуємо окремо.</summary>
    public string Dataset { get; private set; } = Datasets.Structure;

    private ImportRun() { }

    public static class Datasets
    {
        public const string Structure = "structure";
        public const string Absences = "absences";
    }

    /// <summary>Невдалий запуск адаптера: без часу завершення, тож давність даних не оновлює; <c>failed</c> = 1.</summary>
    public static ImportRun AdapterFailed(Guid id, string source, string dataset, DateTimeOffset startedAt) =>
        new(id, source, startedAt, startedAt, 0, 1, dataset) { FinishedAt = null };

    public ImportRun(Guid id, string source, DateTimeOffset startedAt, DateTimeOffset finishedAt, int processed, int failed,
        string dataset = Datasets.Structure)
    {
        Dataset = dataset;
        Id = id;
        Source = source;
        StartedAt = startedAt;
        FinishedAt = finishedAt;
        Processed = processed;
        Failed = failed;
    }
}
