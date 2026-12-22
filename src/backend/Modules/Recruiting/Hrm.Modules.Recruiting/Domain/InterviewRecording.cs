using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Domain;

namespace Hrm.Modules.Recruiting.Domain;

public static class RecordingConsents
{
    public const string Given = "given";
    public const string Refused = "refused";
    public const string Withdrawn = "withdrawn";
    public static readonly IReadOnlyList<string> All = [Given, Refused, Withdrawn];
}

public static class ConsentMethods
{
    public const string Written = "written";
    public const string Email = "email";
    public const string Verbal = "verbal";
    public static readonly IReadOnlyList<string> All = [Written, Email, Verbal];
}

public static class RecordingSources
{
    public const string Upload = "upload";
    public const string Meeting = "meeting";
}

public static class RecordingEraseReasons
{
    public const string Consent = "consent";
    public const string Manual = "manual";
    public const string Retention = "retention";
}

/// <summary>
/// Згода кандидата на запис і сам запис співбесіди (БВ-12, ADR-0037). Без чинної згоди тут немає ні файлу, ні розшифровки; відмова чи відкликання
/// закриває доступ одразу, а вміст стирає обробник <see cref="InterviewRecordingEraseRequested"/>.
/// </summary>
public sealed class InterviewRecording : Entity
{
    public const int TranscriptMax = 100_000;

    public Guid InterviewId { get; private set; }
    public string Consent { get; private set; } = RecordingConsents.Refused;
    public DateOnly ConsentOn { get; private set; }

    /// <summary>Як кандидат дав згоду (<see cref="ConsentMethods"/>); для відмови не потрібно.</summary>
    public string? ConsentMethod { get; private set; }

    /// <summary>Хто вніс відповідь кандидата.</summary>
    public Guid? ConsentByUserId { get; private set; }
    public Guid? FileId { get; private set; }
    public string? FileSource { get; private set; }
    [Sensitive] public string? Transcript { get; private set; }

    /// <summary>Від якого часу рахується строк зберігання: перший доданий вміст.</summary>
    public DateTimeOffset? ContentSince { get; private set; }

    /// <summary>Причина стирання; поки <see cref="ErasedAt"/> порожній, вміст ще стирається і вже нікому не доступний.</summary>
    public string? EraseReason { get; private set; }
    public DateTimeOffset? ErasedAt { get; private set; }

    private InterviewRecording() { }

    public InterviewRecording(Guid interviewId) => InterviewId = interviewId;

    public bool HasContent => FileId is not null || Transcript is not null;
    public bool ErasePending => EraseReason is not null && ErasedAt is null;

    /// <summary>Вміст можна слухати, читати й віддавати AI.</summary>
    public bool IsOpen => Consent == RecordingConsents.Given && !ErasePending;

    public void SetConsent(string consent, DateOnly on, string? method, Guid? by)
    {
        if (consent == RecordingConsents.Given && ErasePending) throw Erasing();
        if (consent == RecordingConsents.Withdrawn && Consent != RecordingConsents.Given)
            throw new AppException("recording_consent_not_given", "Відкликати можна лише дану згоду.", 409);
        Consent = consent;
        ConsentOn = on;
        ConsentMethod = consent == RecordingConsents.Refused ? null : method;
        ConsentByUserId = by;
        if (consent != RecordingConsents.Given && HasContent) RequestErase(RecordingEraseReasons.Consent);
    }

    public void EnsureCanAdd()
    {
        if (Consent != RecordingConsents.Given)
            throw new AppException("recording_consent_required", "Спершу внесіть згоду кандидата на запис.", 409);
        if (ErasePending) throw Erasing();
    }

    public void AttachFile(Guid fileId, string source, DateTimeOffset now)
    {
        EnsureCanAdd();
        if (FileId is not null) throw new AppException("recording_exists", "Запис уже додано. Щоб замінити, спершу видаліть його.", 409);
        FileId = fileId;
        FileSource = source;
        Added(now);
    }

    public void SetTranscript(string text, DateTimeOffset now)
    {
        EnsureCanAdd();
        Transcript = text.Trim();
        Added(now);
    }

    public void RequestErase(string reason)
    {
        if (!HasContent || ErasePending) return;
        EraseReason = reason;
        ErasedAt = null;
        Raise(new InterviewRecordingEraseRequested(InterviewId));
    }

    /// <summary>Файл і результати AI вже стерто.</summary>
    public void Erased(DateTimeOffset now)
    {
        FileId = null;
        FileSource = null;
        Transcript = null;
        ContentSince = null;
        ErasedAt = now;
    }

    private void Added(DateTimeOffset now)
    {
        ContentSince ??= now;
        EraseReason = null;
        ErasedAt = null;
    }

    private static AppException Erasing() => new("recording_erasing", "Попередній запис ще стирається. Повторіть за хвилину.", 409);
}
