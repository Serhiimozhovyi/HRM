using System.Text.Json;
using Hrm.Modules.Files.Contracts;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Modules.Recruiting.Domain;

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
    IReadOnlyList<CandidateFileDto> Files, IReadOnlyList<CandidateApplicationDto> Applications, long Number);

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

public sealed record PublicationDto(Guid Id, string Site, string Url, DateOnly PublishedOn, Guid? ById, string? ByName, DateTimeOffset CreatedAt);

public sealed record VacancyDetailDto(
    VacancySummaryDto Vacancy, int ApplicationsTotal, int ApplicationsActive, IReadOnlyList<PublicationDto> Publications);

public sealed record BoardCardDto(
    Guid ApplicationId, Guid CandidateId, string CandidateName, string Status, DateTimeOffset StageEnteredAt,
    DateTimeOffset? SlaDueAt, bool IsOverdue, bool Shortlisted = false, string? ShortlistSource = null, int? AiScore = null);

public sealed record BoardColumnDto(StageDto Stage, IReadOnlyList<BoardCardDto> Cards);

public sealed record BoardDto(VacancySummaryDto Vacancy, IReadOnlyList<BoardColumnDto> Columns);

public sealed record ApplicationDto(
    Guid Id, Guid CandidateId, Guid VacancyId, string Stage, string StageName, string Status, string? RejectReason,
    DateTimeOffset StageEnteredAt, DateTimeOffset? SlaDueAt, bool IsOverdue, Guid? RecruiterId, bool Shortlisted = false);

public sealed record HiringCardCandidateDto(Guid Id, string FullName, string? Email, IReadOnlyList<string> Phones, string? City);

/// <summary>Висновок СБ у карті найму: без коментаря (його бачить лише роль security).</summary>
public sealed record SecurityConclusionDto(string Conclusion, DateTimeOffset At);

public sealed record SecurityCheckDto(Guid Id, string Conclusion, string? Comment, Guid? ById, string? ByName, DateTimeOffset At);

public sealed record HiringCardDto(
    ApplicationDto Application, HiringCardCandidateDto Candidate, VacancySummaryDto Vacancy, JsonElement Requirements,
    string? RecruiterName, IReadOnlyList<TransitionDto> Stages, IReadOnlyList<ScorecardDto> Scorecards,
    IReadOnlyList<CommentDto> Comments, IReadOnlyList<DecisionDto> Decisions, DecisionDto? Decision,
    SecurityConclusionDto? SecurityConclusion, QuestionnaireStatusInfo? Questionnaire);

public sealed record LetterPreviewDto(string Stage, string StageName, bool HasTemplate, bool CandidateHasEmail, string? Subject, string? Body);

public sealed record PublicationTextDto(Guid VacancyId, string Title, string Text);

internal static class Mapping
{
    public static StageDto ToDto(this PipelineStage s) =>
        new(s.Code, s.Name, s.SortOrder, s.SlaDays, s.IsTerminal, s.NotifyManager, s.CandidateTemplate is not null);

    public static ApplicationDto ToDto(this JobApplication a, DateTimeOffset now, string stageName) =>
        new(a.Id, a.CandidateId, a.VacancyId, a.StageCode, stageName, a.Status.ToString().ToLowerInvariant(), a.RejectReason,
            a.StageEnteredAt, a.SlaDueAt, a.Status == ApplicationStatus.Active && SlaCalculator.IsOverdue(a.SlaDueAt, now), a.RecruiterId, a.IsShortlisted);

    public static CandidateFileDto ToDto(this CandidateFile f, StoredFile stored) =>
        new(f.FileId, f.Kind, stored.Name, stored.Size, stored.ScanStatus, f.CreatedAt);
}
