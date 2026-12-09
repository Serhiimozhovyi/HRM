using Hrm.Platform.Domain;

namespace Hrm.Modules.Recruiting.Domain;

public static class QuestionSetSources
{
    public const string Manual = "manual";
    public const string Ai = "ai";
    public const string AiEdited = "ai_edited";
}

/// <summary>
/// Набір питань до інтерв'ю: вакансії (<see cref="ApplicationId"/> = null) або конкретної заявки. Критерії набору стають
/// рядками форми оцінки інтерв'юера (БВ-18). Один набір на (вакансія, заявка).
/// </summary>
public sealed class InterviewQuestionSet : Entity
{
    public Guid VacancyId { get; private set; }
    public Guid? ApplicationId { get; private set; }
    public string QuestionsJson { get; private set; } = "[]";
    public string CriteriaJson { get; private set; } = "[]";
    public string Source { get; private set; } = QuestionSetSources.Manual;
    public Guid? AiTaskId { get; private set; }
    public string? Model { get; private set; }

    private InterviewQuestionSet() { }

    public InterviewQuestionSet(Guid vacancyId, Guid? applicationId)
    {
        VacancyId = vacancyId;
        ApplicationId = applicationId;
    }

    public void Replace(string questionsJson, string criteriaJson, string source, Guid? aiTaskId, string? model)
    {
        QuestionsJson = questionsJson;
        CriteriaJson = criteriaJson;
        Source = source;
        AiTaskId = aiTaskId;
        Model = model;
    }
}

public static class SuggestionKinds
{
    public const string Field = "field";
    public const string Profile = "profile";
    public const string CandidateRank = "candidate_rank";
    public const string Question = "question";
    public const string Criterion = "criterion";
}

public static class SuggestionDecisions
{
    public const string Accepted = "accepted";
    public const string Edited = "edited";
    public const string Rejected = "rejected";

    public static readonly IReadOnlyList<string> All = [Accepted, Edited, Rejected];
}

/// <summary>
/// Журнал рішень людини за пунктами пропозиції AI: хто (CreatedBy) і коли (CreatedAt) прийняв, виправив чи відхилив. Значень
/// не зберігає: прийняті дані лежать у кандидаті, профілі, заявці й наборі питань.
/// </summary>
public sealed class AiSuggestionDecision : Entity
{
    public Guid AiTaskId { get; private set; }
    public string ItemKind { get; private set; } = "";
    public string ItemKey { get; private set; } = "";
    public string Decision { get; private set; } = "";

    private AiSuggestionDecision() { }

    public AiSuggestionDecision(Guid aiTaskId, string itemKind, string itemKey, string decision)
    {
        AiTaskId = aiTaskId;
        ItemKind = itemKind;
        ItemKey = itemKey;
        Decision = decision;
    }

    public void Change(string decision) => Decision = decision;
}
