namespace Hrm.Platform.Work;

/// <summary>
/// Дія, яку поточний користувач має виконати в модулі-джерелі. <see cref="Key"/> = «kind:id» (стабільний), <see cref="Link"/> —
/// маршрут SPA на наявний екран дії. Без ПІБ кандидатів, оцінок, коментарів і окладів: лише назва дії й підрозділ.
/// </summary>
public sealed record PendingAction(
    string Key, string Module, string Kind, string Title, string Subject, string? DepartmentName,
    DateOnly? DueOn, bool Overdue, string Link);

/// <summary>
/// Порт «вхідних дій» (TDD кабінету керівника, зріз 1). Модуль реєструє реалізацію й сам перевіряє дозволи, область і тогли,
/// так само як відповідний ендпоінт дії: вхідні ніколи не показують більше, ніж користувач може відкрити. Реалізація не
/// посилається на споживача порту, тому нових ребер графа модулів порт не створює.
/// </summary>
public interface IPendingActionSource
{
    /// <summary>Назва модуля-джерела (фільтр «module» у вхідних).</summary>
    string Module { get; }

    /// <summary>Не більше <paramref name="max"/> дій поточного користувача; порожньо, якщо користувача немає чи немає прав.</summary>
    Task<IReadOnlyList<PendingAction>> ForCurrentUser(int max, CancellationToken ct);
}
