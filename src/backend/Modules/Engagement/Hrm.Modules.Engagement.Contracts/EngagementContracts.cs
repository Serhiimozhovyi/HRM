using Hrm.Platform.Messaging;

namespace Hrm.Modules.Engagement.Contracts;

public static class AssemblyMarker;

public static class EngagementFeatureKeys
{
    public const string Enps = "engagement.enps";
    public const string Kpi = "engagement.kpi";
    public const string Agenda = "engagement.agenda";
}

public static class EngagementPermissionCodes
{
    public const string SurveyManage = "engagement.survey.manage";
    public const string ResultRead = "engagement.result.read";
    public const string PlanManage = "engagement.plan.manage";
    public const string KpiManage = "engagement.kpi.manage";
    public const string AgendaOwn = "engagement.agenda.own";
}

/// <summary>Опитування eNPS запущено: запрошення всім учасникам. Кого саме запрошено, Notifications питає в <see cref="ISurveyAudience"/>.</summary>
[IntegrationEvent("engagement.enps-opened")]
public sealed record EnpsOpened(Guid SurveyId) : IIntegrationEvent;

/// <summary>Опитування скоро завершиться. Нагадування йде всім учасникам, а не лише тим, хто не відповів: інакше саме повідомлення видало б участь.</summary>
[IntegrationEvent("engagement.enps-reminder")]
public sealed record EnpsReminder(Guid SurveyId) : IIntegrationEvent;

/// <summary>Нагадування власнику про його подію в календарі. Назви й нотаток в події немає.</summary>
[IntegrationEvent("engagement.agenda-reminder")]
public sealed record AgendaReminder(Guid ItemId, Guid UserId, string Kind, DateTimeOffset StartsAt) : IIntegrationEvent;

/// <summary>Учасники активного опитування й останній день збору; <c>null</c> — опитування вже завершено.</summary>
public sealed record SurveyAudience(DateOnly EndsOn, IReadOnlyList<Guid> PersonIds);

public interface ISurveyAudience
{
    /// <summary>Без перевірки прав: викликає лише підписник подій (Notifications). Хто вже відповів, не повідомляє.</summary>
    Task<SurveyAudience?> Get(Guid surveyId, CancellationToken ct = default);
}

public interface IEngagementJobs
{
    /// <summary>Завершує опитування, строк яких минув, нагадує про опитування й події календаря, прибирає старі події. Повертає кількість змін.</summary>
    Task<int> RunTick(CancellationToken ct = default);
}
