namespace Hrm.Modules.Psychology.Contracts;

/// <summary>
/// Маркер збірки. Contracts психології в зрізі 1 порожні: назовні виходять лише сигнали без змісту (через Notifications.Contracts)
/// й агрегати з порогом (<c>/api/v1/psych/stats</c>). Типи тут мають містити лише числа, дати, коди довідників і id
/// підприємств (архітектурний тест); <c>IPsychAggregateStats</c> з'явиться, коли його потребуватиме кабінет керівника.
/// </summary>
public static class AssemblyMarker;
