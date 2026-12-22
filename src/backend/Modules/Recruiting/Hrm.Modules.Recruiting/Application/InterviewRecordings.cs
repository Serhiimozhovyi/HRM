using System.Text.Json;
using FluentValidation;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.AiTasks.Contracts;
using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.Files.Contracts;
using Hrm.Modules.Recruiting.Application.Ai;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Modules.Recruiting.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.Recruiting.Application;

// Запис співбесіди (БВ-12, Q-07, ADR-0037): згода кандидата, файл або запис із Teams, розшифровка, строк зберігання, стирання.

public static class RecordingFileOwner
{
    /// <summary>Окремий власник: аудіо й більший розмір дозволено лише йому, а не всім файлам рекрутингу.</summary>
    public const string Module = "RecruitingRecordings";
    public const string Interview = "interview";

    /// <summary>Година розмови в m4a або mp3; більше не перевірить антивірус (<see cref="FileScanLimits.MaxBytes"/>).</summary>
    public const long MaxBytes = 60L * 1024 * 1024;
    public static readonly IReadOnlySet<string> Extensions = new HashSet<string> { "mp3", "m4a", "ogg", "wav", "webm", "mp4" };
}

public static class RecordingSettings
{
    /// <summary>Строк зберігання. Стирання необоротне, тож ключ не оголошено в налаштуваннях: його змінює лише міграція.</summary>
    public const string RetentionDays = "recruiting.recording-retention-days";
    public const int DefaultRetentionDays = 90;
}

/// <summary>
/// Згода й стан запису, без вмісту. <paramref name="Consent"/> порожнє — кандидата ще не питали. <paramref name="DeleteOn"/> — коли вміст зітреться сам.
/// <paramref name="CanAdd"/> — можна додати файл чи розшифровку; <paramref name="CanFetch"/> — запис можна забрати із зустрічі.
/// </summary>
public sealed record InterviewRecordingDto(
    Guid InterviewId, string? Consent, DateOnly? ConsentOn, string? ConsentMethod, string? ConsentByName,
    Guid? FileId, string? FileName, long? FileSize, string? FileSource, bool HasTranscript, DateOnly? DeleteOn,
    bool ErasePending, string? EraseReason, DateTimeOffset? ErasedAt, bool CanManage, bool CanAdd, bool CanFetch, AiTaskStateDto Review);

/// <summary>Вміст, перегляд якого йде в журнал доступу.</summary>
public sealed record InterviewRecordingContentDto(string? Transcript, InterviewReviewResult? Review);

internal sealed class RecordingAccess(RecruitingDbContext db, Visibility visibility, IDataScope scope, ICurrentUser user)
{
    /// <summary>
    /// Запис відкривають ті, хто керує співбесідою, її учасники й організатор (якщо досі бачать кандидата). Решта, хто бачить кандидата, запису не
    /// отримує: 404, як для чужої співбесіди.
    /// </summary>
    public async Task<(Interview Interview, bool CanManage)> Readable(Guid id, CancellationToken ct)
    {
        var visible = await visibility.Applications(RecruitingPermissions.CandidateRead, ct);
        var row = await (from i in db.Interviews.AsNoTracking()
                         join a in visible on i.ApplicationId equals a.Id
                         where i.Id == id
                         select new { Interview = i, a.DepartmentId, a.CreatedBy }).FirstOrDefaultAsync(ct) ?? throw InterviewLoader.NotFound();
        var me = user.UserId;
        var manage = await scope.DepartmentIds(RecruitingPermissions.ApplicationMove, ct);
        if (manage.Allows(row.DepartmentId) || (manage.Own && me is not null && row.CreatedBy == me)) return (row.Interview, true);
        if (me is not null && (row.Interview.OrganizerUserId == me || await db.InterviewParticipants.AnyAsync(p => p.InterviewId == id && p.UserId == me, ct)))
            return (row.Interview, false);
        throw InterviewLoader.NotFound();
    }
}

/// <summary>Файл запису: ті самі права, що в <see cref="RecordingAccess"/>, і лише за чинної згоди.</summary>
internal sealed class RecordingFileAccessPolicy(RecordingAccess access, RecruitingDbContext db, ICurrentUser user, IFeatureToggles toggles) : IFileAccessPolicy
{
    public string OwnerModule => RecordingFileOwner.Module;
    public string OwnerType => RecordingFileOwner.Interview;

    public async Task<bool> CanRead(Guid ownerId, Guid fileId, CancellationToken ct = default)
    {
        if (!user.Has(RecruitingPermissions.CandidateRead) || !await toggles.IsEnabled(RecruitingFeatureKeys.InterviewRecording, ct)) return false;
        var recording = await db.InterviewRecordings.AsNoTracking().FirstOrDefaultAsync(r => r.InterviewId == ownerId && r.FileId == fileId, ct);
        if (recording is not { IsOpen: true }) return false;
        try { await access.Readable(ownerId, ct); return true; }
        catch (NotFoundException) { return false; }
    }
}

internal sealed class RecordingViews(
    RecruitingDbContext db, IFileStore files, IAccessDirectory access, IAiTaskResults results, IMeetingRecordings meetings, ISettings settings, TimeProvider time)
{
    public async Task<InterviewRecordingDto> Build(Interview interview, bool canManage, CancellationToken ct)
    {
        var r = await db.InterviewRecordings.AsNoTracking().FirstOrDefaultAsync(x => x.InterviewId == interview.Id, ct);
        if (r is null)
            return new(interview.Id, null, null, null, null, null, null, null, null, false, null, false, null, null, canManage, false, false, AiTaskStates.From(null));
        var file = r is { IsOpen: true, FileId: { } fileId } ? (await files.Describe([fileId], ct)).FirstOrDefault() : null;
        var by = r.ConsentByUserId is { } user ? (await access.GetUsers([user], ct)).FirstOrDefault()?.Name : null;
        var hasTranscript = r is { IsOpen: true, Transcript: not null };
        var canAdd = canManage && r.IsOpen && RecordingRules.Refusal(interview, time.GetUtcNow()) is null;
        var review = hasTranscript ? await results.Latest(RecruitingAiTypes.InterviewReview, RecruitingAiTypes.SubjectInterview, interview.Id, ct) : null;
        DateOnly? deleteOn = r is { IsOpen: true, ContentSince: { } since } ? KyivCalendar.DateOf(since.AddDays(await RecordingRules.Retention(settings, ct))) : null;
        return new(interview.Id, r.Consent, r.ConsentOn, r.ConsentMethod, by, file?.Id, file?.Name, file?.Size, file is null ? null : r.FileSource,
            hasTranscript, deleteOn, r.ErasePending, r.EraseReason, r.ErasedAt, canManage, canAdd,
            canAdd && r.FileId is null && interview.CalendarEventId is not null && meetings.Name != MeetingRecordingAdapters.Manual, AiTaskStates.From(review));
    }
}

internal static class RecordingRules
{
    /// <summary>Чому до співбесіди не можна додати запис; null — можна.</summary>
    public static string? Refusal(Interview interview, DateTimeOffset now) =>
        interview.Status is InterviewStatuses.Cancelled or InterviewStatuses.NoShow ? "Співбесіда не відбулася: запису до неї немає."
        : interview.StartsAt > now ? "Співбесіда ще не почалася." : null;

    public static void EnsureCanAdd(Interview interview, DateTimeOffset now)
    {
        if (Refusal(interview, now) is { } message) throw new AppException("interview_not_held", message, 409);
    }

    public static async Task<int> Retention(ISettings settings, CancellationToken ct) =>
        Math.Max(1, await settings.Get(RecordingSettings.RetentionDays, RecordingSettings.DefaultRetentionDays, ct));

    public static async Task<InterviewRecording> Load(RecruitingDbContext db, Guid interviewId, CancellationToken ct) =>
        await db.InterviewRecordings.FirstOrDefaultAsync(r => r.InterviewId == interviewId, ct)
        ?? throw new AppException("recording_consent_required", "Спершу внесіть згоду кандидата на запис.", 409);
}

/// <summary>Додавання й стирання вмісту; викликають і обробники запитів, і Worker.</summary>
internal sealed class RecordingStore(
    RecruitingDbContext db, IFileStore files, IAiTaskEraser ai, IMeetingRecordings meetings, TimeProvider time, ILogger<RecordingStore> logger)
{
    public async Task Attach(Guid interviewId, Stream content, string name, string contentType, string source, string? transcript, CancellationToken ct)
    {
        var recording = await RecordingRules.Load(db, interviewId, ct);
        recording.EnsureCanAdd();
        if (recording.FileId is not null) throw new AppException("recording_exists", "Запис уже додано. Щоб замінити, спершу видаліть його.", 409);
        var stored = await files.Save(new FileOwner(RecordingFileOwner.Module, RecordingFileOwner.Interview, interviewId), content, name, contentType, ct);
        try
        {
            // Завантаження триває довго: за цей час кандидат міг відкликати згоду, тож стан читаємо знову.
            await db.Entry(recording).ReloadAsync(ct);
            recording.AttachFile(stored.Id, source, time.GetUtcNow());
            if (transcript is not null && recording.Transcript is null) recording.SetTranscript(transcript, time.GetUtcNow());
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            await files.Delete(stored.Id, CancellationToken.None);
            throw;
        }
    }

    /// <summary>Забирає запис із зустрічі; false — його ще немає. Завеликий файл не беремо, але розшифровка лишається корисною й без нього.</summary>
    public async Task<bool> Fetch(Interview interview, CancellationToken ct)
    {
        var recording = await RecordingRules.Load(db, interview.Id, ct);
        recording.EnsureCanAdd();
        if (interview.CalendarEventId is not { } eventId || await meetings.Find(eventId, ct) is not { } found) return false;
        var transcript = string.IsNullOrWhiteSpace(found.Transcript) ? null
            : found.Transcript.Length > InterviewRecording.TranscriptMax ? found.Transcript[..InterviewRecording.TranscriptMax] : found.Transcript;
        try
        {
            await using var content = await found.Open(ct);
            await Attach(interview.Id, content, found.FileName, found.ContentType, RecordingSources.Meeting, transcript, ct);
        }
        catch (AppException ex) when (ex.Code == "file_too_large" && transcript is not null)
        {
            logger.LogWarning("Запис співбесіди {InterviewId} завеликий: збережено лише розшифровку", interview.Id);
            recording.SetTranscript(transcript, time.GetUtcNow());
            await db.SaveChangesAsync(ct);
        }
        return true;
    }

    /// <summary>Спершу файл і результати AI, потім рядок: збій лишає позначку «стирається», і стирання повториться.</summary>
    public async Task Erase(Guid interviewId, CancellationToken ct)
    {
        var recording = await db.InterviewRecordings.FirstOrDefaultAsync(r => r.InterviewId == interviewId, ct);
        if (recording is not { ErasePending: true }) return;
        if (recording.FileId is { } fileId) await files.Delete(fileId, ct);
        await ai.Erase(RecruitingAiTypes.InterviewReview, RecruitingAiTypes.SubjectInterview, interviewId, ct);
        recording.Erased(time.GetUtcNow());
        await db.SaveChangesAsync(ct);
    }
}

internal sealed class InterviewRecordingEraseHandler(RecordingStore store) : IIntegrationEventHandler<InterviewRecordingEraseRequested>
{
    public Task Handle(InterviewRecordingEraseRequested evt, CancellationToken ct) => store.Erase(evt.InterviewId, ct);
}

public sealed record GetInterviewRecordingQuery(Guid InterviewId) : IQuery<InterviewRecordingDto>;

internal sealed class GetInterviewRecordingHandler(RecordingAccess access, RecordingViews views) : IQueryHandler<GetInterviewRecordingQuery, InterviewRecordingDto>
{
    public async Task<InterviewRecordingDto> Handle(GetInterviewRecordingQuery query, CancellationToken ct)
    {
        var (interview, canManage) = await access.Readable(query.InterviewId, ct);
        return await views.Build(interview, canManage, ct);
    }
}

public sealed record GetInterviewRecordingContentQuery(Guid InterviewId) : IQuery<InterviewRecordingContentDto>;

internal sealed class GetInterviewRecordingContentHandler(RecordingAccess access, RecruitingDbContext db, IAiTaskResults results, IAccessLog log)
    : IQueryHandler<GetInterviewRecordingContentQuery, InterviewRecordingContentDto>
{
    public async Task<InterviewRecordingContentDto> Handle(GetInterviewRecordingContentQuery query, CancellationToken ct)
    {
        var (interview, _) = await access.Readable(query.InterviewId, ct);
        var recording = await db.InterviewRecordings.AsNoTracking().FirstOrDefaultAsync(r => r.InterviewId == interview.Id, ct);
        if (recording is not { IsOpen: true, Transcript: { } transcript }) return new(null, null);
        await log.Record("InterviewRecording", interview.Id, AccessActions.View, ct);
        var view = await results.Latest(RecruitingAiTypes.InterviewReview, RecruitingAiTypes.SubjectInterview, interview.Id, ct);
        return new(transcript, view is { Status: AiTaskStatuses.Completed, Result: { } r } ? r.Deserialize<InterviewReviewResult>(AiJson.Web) : null);
    }
}

public sealed record SetRecordingConsentCommand(Guid InterviewId, string Consent, DateOnly On, string? Method) : ICommand<InterviewRecordingDto>;

internal sealed class SetRecordingConsentValidator : AbstractValidator<SetRecordingConsentCommand>
{
    public SetRecordingConsentValidator(TimeProvider time)
    {
        RuleFor(x => x.Consent).Must(RecordingConsents.All.Contains).WithMessage("Відповідь кандидата: given, refused або withdrawn.");
        RuleFor(x => x.On).Must(d => d != default && d <= KyivCalendar.DateOf(time.GetUtcNow())).WithMessage("Вкажіть дату відповіді, не пізнішу за сьогодні.");
        RuleFor(x => x.Method).Must(m => m is not null && ConsentMethods.All.Contains(m)).When(x => x.Consent != RecordingConsents.Refused)
            .WithMessage("Вкажіть, як кандидат відповів: written, email або verbal.");
    }
}

internal sealed class SetRecordingConsentHandler(RecruitingDbContext db, Visibility visibility, RecordingViews views, ICurrentUser user)
    : ICommandHandler<SetRecordingConsentCommand, InterviewRecordingDto>
{
    public Task<InterviewRecordingDto> Handle(SetRecordingConsentCommand command, CancellationToken ct) => Concurrency.Retry(db, async () =>
    {
        var (interview, _) = await InterviewLoader.Managed(db, visibility, command.InterviewId, ct);
        var recording = await db.InterviewRecordings.FirstOrDefaultAsync(r => r.InterviewId == interview.Id, ct);
        if (recording is null) db.InterviewRecordings.Add(recording = new InterviewRecording(interview.Id));
        recording.SetConsent(command.Consent, command.On, command.Method, user.UserId);
        await db.SaveChangesAsync(ct);
        return await views.Build(interview, true, ct);
    });
}

public sealed record UploadRecordingCommand(Guid InterviewId, Stream Content, string FileName, string ContentType) : ICommand<InterviewRecordingDto>;

internal sealed class UploadRecordingHandler(RecruitingDbContext db, Visibility visibility, RecordingStore store, RecordingViews views, TimeProvider time)
    : ICommandHandler<UploadRecordingCommand, InterviewRecordingDto>
{
    public async Task<InterviewRecordingDto> Handle(UploadRecordingCommand command, CancellationToken ct)
    {
        var (interview, _) = await InterviewLoader.Managed(db, visibility, command.InterviewId, ct);
        RecordingRules.EnsureCanAdd(interview, time.GetUtcNow());
        await store.Attach(interview.Id, command.Content, command.FileName, command.ContentType, RecordingSources.Upload, null, ct);
        return await views.Build(interview, true, ct);
    }
}

public sealed record FetchRecordingCommand(Guid InterviewId) : ICommand<InterviewRecordingDto>;

internal sealed class FetchRecordingHandler(RecruitingDbContext db, Visibility visibility, RecordingStore store, RecordingViews views, TimeProvider time)
    : ICommandHandler<FetchRecordingCommand, InterviewRecordingDto>
{
    public async Task<InterviewRecordingDto> Handle(FetchRecordingCommand command, CancellationToken ct)
    {
        var (interview, _) = await InterviewLoader.Managed(db, visibility, command.InterviewId, ct);
        RecordingRules.EnsureCanAdd(interview, time.GetUtcNow());
        if (!await store.Fetch(interview, ct))
            throw new AppException("recording_not_ready", "У зустрічі ще немає запису. Спробуйте пізніше або завантажте файл.", 409);
        return await views.Build(interview, true, ct);
    }
}

public sealed record SetTranscriptCommand(Guid InterviewId, string Text) : ICommand<InterviewRecordingDto>;

internal sealed class SetTranscriptValidator : AbstractValidator<SetTranscriptCommand>
{
    public SetTranscriptValidator() => RuleFor(x => x.Text).NotEmpty().WithMessage("Вставте текст розшифровки.")
        .MaximumLength(InterviewRecording.TranscriptMax).WithMessage("Розшифровка — до 100 000 символів.");
}

internal sealed class SetTranscriptHandler(RecruitingDbContext db, Visibility visibility, RecordingViews views, TimeProvider time)
    : ICommandHandler<SetTranscriptCommand, InterviewRecordingDto>
{
    public Task<InterviewRecordingDto> Handle(SetTranscriptCommand command, CancellationToken ct) => Concurrency.Retry(db, async () =>
    {
        var (interview, _) = await InterviewLoader.Managed(db, visibility, command.InterviewId, ct);
        RecordingRules.EnsureCanAdd(interview, time.GetUtcNow());
        (await RecordingRules.Load(db, interview.Id, ct)).SetTranscript(command.Text, time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return await views.Build(interview, true, ct);
    });
}

public sealed record DeleteRecordingCommand(Guid InterviewId) : ICommand<InterviewRecordingDto>;

internal sealed class DeleteRecordingHandler(RecruitingDbContext db, Visibility visibility, RecordingViews views) : ICommandHandler<DeleteRecordingCommand, InterviewRecordingDto>
{
    public Task<InterviewRecordingDto> Handle(DeleteRecordingCommand command, CancellationToken ct) => Concurrency.Retry(db, async () =>
    {
        var (interview, _) = await InterviewLoader.Managed(db, visibility, command.InterviewId, ct);
        if (await db.InterviewRecordings.FirstOrDefaultAsync(r => r.InterviewId == interview.Id, ct) is { } recording)
        {
            recording.RequestErase(RecordingEraseReasons.Manual);
            await db.SaveChangesAsync(ct);
        }
        return await views.Build(interview, true, ct);
    });
}

/// <summary>Джоба <c>recruiting-recordings</c>: стирає вміст після строку зберігання й забирає записи онлайн-зустрічей.</summary>
internal sealed class RecordingJobs(
    RecruitingDbContext db, RecordingStore store, IMeetingRecordings meetings, ISettings settings, TimeProvider time, ILogger<RecordingJobs> logger) : IRecordingJobs
{
    private const int Batch = 200;

    /// <summary>Скільки днів після зустрічі шукаємо її запис: Teams готує його від хвилин до доби.</summary>
    private const int FetchDays = 3;

    public async Task<int> EraseExpired(CancellationToken ct = default)
    {
        var before = time.GetUtcNow().AddDays(-await RecordingRules.Retention(settings, ct));
        // Разом з простроченими беремо й ті, чиє стирання раніше не вдалося.
        var ids = await db.InterviewRecordings.AsNoTracking().Where(r => r.ContentSince < before || (r.EraseReason != null && r.ErasedAt == null))
            .OrderBy(r => r.Id).Select(r => r.InterviewId).ToListAsync(ct);
        return await Each(ids, async id =>
        {
            var recording = await db.InterviewRecordings.FirstAsync(r => r.InterviewId == id, ct);
            recording.RequestErase(RecordingEraseReasons.Retention);
            await db.SaveChangesAsync(ct);
            await store.Erase(id, ct);
            return true;
        }, "стерти", ct);
    }

    public async Task<int> FetchFromMeetings(CancellationToken ct = default)
    {
        if (meetings.Name == MeetingRecordingAdapters.Manual) return 0;
        var now = time.GetUtcNow();
        var since = now.AddDays(-FetchDays);
        var ids = await (from i in db.Interviews.AsNoTracking()
                         join r in db.InterviewRecordings.AsNoTracking() on i.Id equals r.InterviewId
                         where i.CalendarEventId != null && i.EndsAt <= now && i.EndsAt > since
                               && i.Status != InterviewStatuses.Cancelled && i.Status != InterviewStatuses.NoShow
                               && r.Consent == RecordingConsents.Given && r.FileId == null && r.Transcript == null && r.EraseReason == null
                         orderby i.EndsAt
                         select i.Id).Take(Batch).ToListAsync(ct);
        return await Each(ids, async id => await store.Fetch(await db.Interviews.AsNoTracking().FirstAsync(i => i.Id == id, ct), ct), "забрати", ct);
    }

    /// <summary>Одна співбесіда — одна спроба: збій сховища чи Teams на ній не зупиняє решту, наступний запуск повторить.</summary>
    private async Task<int> Each(List<Guid> ids, Func<Guid, Task<bool>> action, string verb, CancellationToken ct)
    {
        var total = 0;
        foreach (var id in ids)
        {
            db.ChangeTracker.Clear();
            try { if (await action(id)) total++; }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Не вдалося {Action} запис співбесіди {InterviewId}: {Error}", verb, id, ex.GetType().Name);
            }
        }
        db.ChangeTracker.Clear();
        return total;
    }
}
