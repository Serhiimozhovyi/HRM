using System.Text.Json;
using Hrm.Modules.Files.Contracts;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Modules.Recruiting.Infrastructure;

namespace Hrm.Modules.Recruiting.Application;

public sealed record StageDto(string Code, string Name, int SortOrder, int? SlaDays, bool IsTerminal, bool NotifyManager, bool HasLetter);

public sealed record SourceDto(string Code, string Name);

public sealed record CandidateFileDto(Guid FileId, string Kind, string Name, long Size, string ScanStatus, DateTimeOffset CreatedAt);

public sealed record CandidateApplicationDto(
    Guid Id, Guid VacancyId, string VacancyTitle, string DepartmentName, string Stage, string StageName, string Status,
    DateTimeOffset StageEnteredAt, DateTimeOffset? SlaDueAt, bool IsOverdue);

public sealed record CandidateDto(
    Guid Id, string FullName, string? Email, IReadOnlyList<string> Phones, string? City, string SourceCode, string SourceName,
    DateOnly ConsentGivenOn, Guid? MergedIntoId, DateTimeOffset CreatedAt, Guid? CreatedBy,
    IReadOnlyList<CandidateFileDto> Files, IReadOnlyList<CandidateApplicationDto> Applications, long Number,
    IReadOnlyList<ReserveEventDto> ReserveHistory, DateTimeOffset? ReserveSince = null, int? ReserveDays = null);

public sealed record CandidateListItemDto(
    Guid Id, string FullName, string? Email, IReadOnlyList<string> Phones, string? City, string SourceCode, DateTimeOffset CreatedAt);

public sealed record CandidateMatchDto(
    Guid Id, string FullName, string? Email, IReadOnlyList<string> Phones, IReadOnlyList<string> Reasons, double NameSimilarity);

public sealed record TransitionDto(
    Guid Id, string? FromStage, string ToStage, string ToStageName, DateTimeOffset At, Guid? ById, string? ByName,
    string? Comment, bool LetterSent);

public sealed record ScorecardDto(
    Guid Id, string Stage, Guid? AuthorId, string? AuthorName, IReadOnlyDictionary<string, int> Scores, string Recommendation,
    string? Comment, DateTimeOffset CreatedAt);

public sealed record CommentDto(Guid Id, Guid? AuthorId, string? AuthorName, string Text, DateTimeOffset CreatedAt);

public sealed record DecisionDto(Guid Id, string Decision, string? Comment, Guid? ById, string? ByName, DateTimeOffset At);

public sealed record VacancySummaryDto(
    Guid Id, string Title, string DepartmentName, string Status, int Openings, int Hired, DateTimeOffset OpenedAt, DateTimeOffset? ClosedAt);

/// <summary>Оголошення на сайті. <paramref name="SiteCode"/> порожній — посилання внесли вручну; <paramref name="Url"/> порожнє, доки сайт не відповів.</summary>
public sealed record PublicationDto(
    Guid Id, string Site, string? Url, DateOnly PublishedOn, Guid? ById, string? ByName, DateTimeOffset CreatedAt,
    string? SiteCode, string Status, string? Error, DateTimeOffset? SyncedAt, DateTimeOffset? ClosedAt);

public sealed record VacancyDetailDto(
    VacancySummaryDto Vacancy, int ApplicationsTotal, int ApplicationsActive, IReadOnlyList<PublicationDto> Publications);

/// <summary>
/// Картка найму на дошці. <c>Version</c> — версія етапу найму для <c>moveApplication</c> (перетягування шле її назад); вона росте лише
/// при зміні етапу чи статусу. <c>DaysOnStage</c> і <c>OverdueDays</c> — календарні доби за Києвом, лише для активного найму
/// (<c>OverdueDays</c> — <c>null</c>, якщо не прострочено; для закритого обидва <c>null</c>).
/// </summary>
public sealed record BoardCardDto(
    Guid ApplicationId, Guid CandidateId, string CandidateName, string Status, DateTimeOffset StageEnteredAt,
    DateTimeOffset? SlaDueAt, bool IsOverdue, bool Shortlisted = false, string? ShortlistSource = null, int? AiScore = null,
    long Number = 0, int Version = 0, int? DaysOnStage = null, int? OverdueDays = null);

public sealed record BoardColumnDto(StageDto Stage, IReadOnlyList<BoardCardDto> Cards);

public sealed record BoardDto(VacancySummaryDto Vacancy, IReadOnlyList<BoardColumnDto> Columns);

/// <summary>Стан листа після переходу: <c>queued</c> — поставлено в чергу (не «надіслано»), інакше причина, чому не поставлено.</summary>
public sealed record LetterStatusDto(bool Requested, string Status);

public static class LetterStatuses
{
    public const string Queued = "queued";
    public const string ToggleOff = "toggle_off";
    public const string NoTemplate = "no_template";
    public const string NoEmail = "no_email";
    public const string NotRequested = "not_requested";

    public static LetterStatusDto Of(bool requested, bool toggleOn, string? template, bool candidateHasEmail) =>
        new(requested, !requested ? NotRequested : !toggleOn ? ToggleOff : template is null ? NoTemplate : !candidateHasEmail ? NoEmail : Queued);
}

/// <summary>
/// Найм (кандидат × вакансія). <c>Version</c> — версія етапу (<c>stage_version</c>), її шле клієнт у <c>moveApplication</c>; росте лише при
/// зміні етапу чи статусу. <c>SlaDays</c> — SLA поточного етапу з довідника; <c>SlaDueAt</c> зафіксовано при вході на етап. <c>OverdueDays</c> і
/// <c>DaysOnStage</c> — календарні доби за Києвом (<c>OverdueDays</c> — <c>null</c>, якщо не прострочено). SLA-поля (<c>SlaDays</c>,
/// <c>DaysOnStage</c>, <c>OverdueDays</c>) є лише в активного найму, у закритого — <c>null</c>. <c>TransitionId</c> і <c>Letter</c> — лише у
/// відповіді на перехід і створення.
/// </summary>
public sealed record ApplicationDto(
    Guid Id, Guid CandidateId, Guid VacancyId, string Stage, string StageName, string Status, string? RejectReason,
    DateTimeOffset StageEnteredAt, DateTimeOffset? SlaDueAt, bool IsOverdue, Guid? RecruiterId, bool Shortlisted = false,
    long Number = 0, int Version = 0, int? SlaDays = null, int? OverdueDays = null, int? DaysOnStage = null, Guid? TransitionId = null,
    LetterStatusDto? Letter = null);

public sealed record HiringCardCandidateDto(Guid Id, string FullName, string? Email, IReadOnlyList<string> Phones, string? City);

/// <summary>Висновок СБ у карті найму: без коментаря (його бачить лише роль security).</summary>
public sealed record SecurityConclusionDto(string Conclusion, DateTimeOffset At);

public sealed record SecurityCheckDto(Guid Id, string Conclusion, string? Comment, Guid? ById, string? ByName, DateTimeOffset At);

public sealed record HiringCardDto(
    ApplicationDto Application, HiringCardCandidateDto Candidate, VacancySummaryDto Vacancy, JsonElement Requirements,
    string? RecruiterName, IReadOnlyList<TransitionDto> Stages, IReadOnlyList<ScorecardDto> Scorecards,
    IReadOnlyList<CommentDto> Comments, IReadOnlyList<DecisionDto> Decisions, DecisionDto? Decision,
    SecurityConclusionDto? SecurityConclusion, QuestionnaireStatusInfo? Questionnaire, PsychConclusionDto? PsychConclusion = null);

/// <summary>
/// Передана картка психолога в карті найму (ADR-0024): код висновку, вид, дати, редакція, прийняття відповідальності (хто — з Access) і, за тоглом
/// <c>psych.assessments.adaptation-notes</c>, рекомендації для адаптації. Коментаря психолога немає.
/// </summary>
public sealed record PsychConclusionItemDto(
    Guid AssessmentId, string Conclusion, string ActivityType, DateOnly HeldOn, DateTimeOffset FinalizedAt, int Revision, DateTimeOffset? AmendedAt,
    Guid? ResponsibilityBy, string? ResponsibilityByName, DateTimeOffset? ResponsibilityAt, int? ResponsibilityRevision, bool ResponsibilityCurrent, bool ResponsibilityRequired,
    [property: Hrm.Platform.Domain.Sensitive] string? AdaptationNotes)
{
    // ToString не друкує висновок і рекомендації (логи, винятки).
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append(nameof(AssessmentId)).Append(" = ").Append(AssessmentId).Append(", ").Append(nameof(Revision)).Append(" = ").Append(Revision);
        return true;
    }
}

/// <summary>
/// Висновок психолога в карті найму: <c>state</c> — <c>none</c> (переданих карток немає), <c>final</c> (<c>items</c> — передана картка заявки,
/// щонайбільше одна) чи <c>unavailable</c> (Psychology недоступна або не записався журнал доступу; <c>items</c> порожній).
/// </summary>
public sealed record PsychConclusionDto(string State, IReadOnlyList<PsychConclusionItemDto> Items)
{
    public static PsychConclusionDto None { get; } = new(PsychConclusionStates.None, []);

    public static async Task<PsychConclusionDto> From(PsychHiringConclusion conclusion, Hrm.Modules.Access.Contracts.IAccessDirectory access, CancellationToken ct)
    {
        var ids = conclusion.Items.Where(i => i.ResponsibilityBy is not null).Select(i => i.ResponsibilityBy!.Value).Distinct().ToList();
        var names = ids.Count == 0 ? [] : (await access.GetUsers(ids, ct)).ToDictionary(u => u.UserId, u => u.Name);
        return new PsychConclusionDto(conclusion.State, conclusion.Items.Select(i => new PsychConclusionItemDto(
            i.AssessmentId, i.Conclusion, i.ActivityType, i.HeldOn, i.FinalizedAt, i.Revision, i.AmendedAt, i.ResponsibilityBy,
            i.ResponsibilityBy is { } by ? names.GetValueOrDefault(by) : null, i.ResponsibilityAt, i.ResponsibilityRevision, i.ResponsibilityCurrent,
            i.ResponsibilityRequired, i.AdaptationNotes)).ToList());
    }
}

public sealed record LetterPreviewDto(string Stage, string StageName, bool HasTemplate, bool CandidateHasEmail, string? Subject, string? Body);

public sealed record PublicationTextDto(Guid VacancyId, string Title, string Text);

/// <summary>SLA-поля найму: лише для активного (<c>Active</c>); закритий найм — <c>isOverdue: false</c> і <c>null</c> у решті.</summary>
internal readonly record struct Sla(bool IsOverdue, int? OverdueDays, int? DaysOnStage)
{
    public static Sla Of(ApplicationStatus status, DateTimeOffset? slaDueAt, DateTimeOffset stageEnteredAt, DateTimeOffset now)
    {
        if (status != ApplicationStatus.Active) return new(false, null, null);
        var overdue = SlaCalculator.IsOverdue(slaDueAt, now);
        return new(overdue, overdue ? SlaCalculator.OverdueDays(slaDueAt, now) : null, SlaCalculator.DaysOnStage(stageEnteredAt, now));
    }
}

internal static class Mapping
{
    public static StageDto ToDto(this PipelineStage s) =>
        new(s.Code, s.Name, s.SortOrder, s.SlaDays, s.IsTerminal, s.NotifyManager, s.CandidateTemplate is not null);

    public static ApplicationDto ToDto(
        this JobApplication a, DateTimeOffset now, string stageName, int? slaDays, Guid? transitionId = null, LetterStatusDto? letter = null)
    {
        var sla = Sla.Of(a.Status, a.SlaDueAt, a.StageEnteredAt, now);
        return new(a.Id, a.CandidateId, a.VacancyId, a.StageCode, stageName, a.Status.ToString().ToLowerInvariant(), a.RejectReason,
            a.StageEnteredAt, a.SlaDueAt, sla.IsOverdue, a.RecruiterId, a.IsShortlisted, a.Number, a.StageVersion,
            a.Status == ApplicationStatus.Active ? slaDays : null, sla.OverdueDays, sla.DaysOnStage, transitionId, letter);
    }

    public static CandidateFileDto ToDto(this CandidateFile f, StoredFile stored) =>
        new(f.FileId, f.Kind, stored.Name, stored.Size, stored.ScanStatus, f.CreatedAt);
}
