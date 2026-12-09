using System.ComponentModel.DataAnnotations;

namespace Hrm.Modules.Recruiting.Application.Ai;

// Результати AI-задач (v1). Атрибути обмежень дають і JSON Schema для агента, і серверну перевірку (AiResultSchema).
// `required` — поле має бути в JSON (інакше 422 від строгого розбору); null у ненульовому полі відхиляє RespectNullableAnnotations.

public sealed record ExperienceItem
{
    [MaxLength(200)] public string Position { get; init; } = "";
    [MaxLength(200)] public string Company { get; init; } = "";
    [MaxLength(50)] public string Years { get; init; } = "";
    [MaxLength(2000)] public string Description { get; init; } = "";
}

public sealed record EducationItem
{
    [MaxLength(200)] public string Institution { get; init; } = "";
    [MaxLength(200)] public string Speciality { get; init; } = "";
    [MaxLength(50)] public string Years { get; init; } = "";
}

public sealed record LanguageItem
{
    [MaxLength(50)] public string Language { get; init; } = "";
    [MaxLength(50)] public string Level { get; init; } = "";
}

public static class ResumeFields
{
    public const string FullName = "fullName";
    public const string Email = "email";
    public const string Phones = "phones";
    public const string City = "city";
    public const string Summary = "summary";
    public const string TotalExperienceYears = "totalExperienceYears";
    public const string Experience = "experience";
    public const string Education = "education";
    public const string Skills = "skills";
    public const string Languages = "languages";

    public static readonly IReadOnlyList<string> Contact = [FullName, Email, Phones, City];
    public static readonly IReadOnlyList<string> Profile = [Summary, TotalExperienceYears, Skills, Languages, Experience, Education];
}

/// <summary>Розбір резюме: контакти, місто, коротке резюме, досвід, освіта, навички, мови; довіра по полях 0–1.</summary>
public sealed record ResumeParseResult
{
    [MaxLength(300)] public string? FullName { get; init; }
    [MaxLength(5)] public List<string> Emails { get; init; } = [];
    [MaxLength(5)] public List<string> Phones { get; init; } = [];
    [MaxLength(100)] public string? City { get; init; }
    [MaxLength(4000)] public string? Summary { get; init; }
    [Range(0, 80)] public double? TotalExperienceYears { get; init; }
    [MaxLength(30)] public List<ExperienceItem> Experience { get; init; } = [];
    [MaxLength(10)] public List<EducationItem> Education { get; init; } = [];
    [MaxLength(60)] public List<string> Skills { get; init; } = [];
    [MaxLength(10)] public List<LanguageItem> Languages { get; init; } = [];

    /// <summary>Ключ поля (<see cref="ResumeFields"/>) → довіра 0–1.</summary>
    public Dictionary<string, double> Confidence { get; init; } = [];
    [MaxLength(20)] public List<string> Warnings { get; init; } = [];
}

public static class FitLevels
{
    public const string Strong = "strong";
    public const string Partial = "partial";
    public const string Weak = "weak";
    public static readonly IReadOnlyList<string> All = [Strong, Partial, Weak];
}

public sealed record RankItem
{
    [MaxLength(10)] public required string Alias { get; init; } = "";
    [Range(0, 100)] public required int Score { get; init; }
    [MaxLength(10)] public required string Fit { get; init; } = "";
    [MaxLength(10)] public List<string> Strengths { get; init; } = [];
    [MaxLength(10)] public List<string> Gaps { get; init; } = [];
    [MaxLength(1500)] public string Explanation { get; init; } = "";
}

/// <summary>Рейтинг short list: кожен псевдонім рівно один раз; AI нікого не відхиляє й не переміщує.</summary>
public sealed record ShortlistResult
{
    [MaxLength(10)] public List<string> Criteria { get; init; } = [];
    [MaxLength(100)] public required List<RankItem> Ranking { get; init; } = [];
}

public static class QuestionTypes
{
    public const string Behavioral = "behavioral";
    public const string Technical = "technical";
    public const string Situational = "situational";
    public static readonly IReadOnlyList<string> All = [Behavioral, Technical, Situational];
}

public sealed record QuestionItem
{
    [MaxLength(100)] public required string Competency { get; init; } = "";
    [MaxLength(600)] public required string Question { get; init; } = "";
    [MaxLength(20)] public required string Type { get; init; } = "";
    [MaxLength(600)] public string ListenFor { get; init; } = "";
}

public sealed record CriterionItem
{
    [MaxLength(50)] public required string Key { get; init; } = "";
    [MaxLength(100)] public required string Name { get; init; } = "";
    [MaxLength(300)] public string Description { get; init; } = "";
}

public sealed record InterviewQuestionsResult
{
    [MinLength(5), MaxLength(30)] public required List<QuestionItem> Questions { get; init; } = [];
    [MaxLength(15)] public List<CriterionItem> Criteria { get; init; } = [];
}
