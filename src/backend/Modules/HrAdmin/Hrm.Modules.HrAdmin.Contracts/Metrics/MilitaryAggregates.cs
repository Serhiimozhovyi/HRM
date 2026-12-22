namespace Hrm.Modules.HrAdmin.Contracts.Metrics;

/// <summary>
/// Військові лічильники підприємства на дату (ADR-0017: лише агрегати, без <c>person_id</c> і без підрозділів нижче підприємства). Підприємство — за
/// підрозділом основного місця роботи запису військового обліку. <see cref="Liable"/> — особи на військовому обліку (призовники, військовозобов'язані,
/// резервісти); <see cref="Reserved"/> — заброньовані на дату; <see cref="ReservedEnding60"/> — бронь закінчується протягом 60 днів;
/// <see cref="Mobilized"/> — мобілізовані; <see cref="DemobilizedActive"/> — демобілізовані, які працюють («припущення — підтвердити», Q-159); <see cref="Deferred"/> — з чинною відстрочкою, без підстави (Q-324).
/// </summary>
public sealed record MilitaryEnterpriseCounts(Guid EnterpriseId, int Liable, int Reserved, int ReservedEnding60, int Mobilized, int DemobilizedActive, int Deferred = 0);

/// <summary>
/// Військові агрегати HR Admin для знімків HR-метрик (Reports). Викликати може лише Reports (архітектурний тест). Кожен виклик пише рядок
/// <c>audit.access_log</c> (сутність <c>military_enterprise</c>, дія <c>aggregate_read</c>, системний актор) до того, як лічильники залишать модуль (fail-closed). Військовий облік вимкнено
/// (тогл <c>hr-military</c> або немає висновку юриста) — <c>null</c>.
/// </summary>
public interface IMilitaryAggregates
{
    Task<IReadOnlyList<MilitaryEnterpriseCounts>?> CountsByEnterprise(DateOnly asOf, CancellationToken ct = default);
}
