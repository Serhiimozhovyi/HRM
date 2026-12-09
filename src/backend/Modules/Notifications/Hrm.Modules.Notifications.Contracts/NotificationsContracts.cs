namespace Hrm.Modules.Notifications.Contracts;

public interface IEmailQueueProcessor
{
    /// <summary>Надсилає листи з черги; повертає кількість надісланих.</summary>
    Task<int> SendPending(CancellationToken ct = default);
}

/// <summary>Дані для підстановки в лист кандидату (змінні Scriban: candidate_name, vacancy, department, stage, comment).</summary>
public sealed record LetterModel(string CandidateName, string Vacancy, string Department, string Stage, string? Comment);

public sealed record RenderedLetter(string Subject, string Body);

public interface ILetterRenderer
{
    /// <summary>Відтворює email-шаблон; null, якщо шаблону з таким кодом немає.</summary>
    Task<RenderedLetter?> Render(string templateCode, LetterModel model, CancellationToken ct = default);
}
