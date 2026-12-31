using Hrm.Platform.Domain;

namespace Hrm.Platform.Work;

/// <summary>
/// Дія, яку поточний користувач має виконати в модулі-джерелі. <see cref="Key"/> = «kind:id» (стабільний), <see cref="Link"/> —
/// маршрут SPA на наявний екран дії. Без оцінок, коментарів і окладів: лише назва дії й підрозділ. <see cref="PersonName"/> — кого стосується дія:
/// джерело заповнює його, лише коли той самий користувач бачить це ім'я на екрані за <see cref="Link"/>; у сповіщення й журнали він не потрапляє.
/// Конфіденційні звернення, військовий облік і ветерани лишаються без імені.
/// </summary>
public sealed record PendingAction(
    string Key, string Module, string Kind, string Title, string Subject, string? DepartmentName,
    DateOnly? DueOn, bool Overdue, string Link, [property: Sensitive] string? PersonName = null);

/// <summary>
/// Дії одного джерела: <see cref="Items"/> — не більше <c>max</c> перших (після об'єднання видів дій джерела), а
/// <see cref="Total"/> і <see cref="OverdueTotal"/> — справжні кількості (COUNT), для лічильника в меню. <see cref="Truncated"/> —
/// список обрізано лімітом, показано не всі дії.
/// </summary>
public sealed record PendingActionPage(IReadOnlyList<PendingAction> Items, int Total, int OverdueTotal)
{
    public static readonly PendingActionPage Empty = new([], 0, 0);

    public bool Truncated => Items.Count < Total;
}

public static class PendingActionOrder
{
    /// <summary>Спершу прострочені, далі за строком (без строку — в кінці), для рівних — за ключем (стабільний порядок); без дублів за ключем.</summary>
    public static IReadOnlyList<PendingAction> Sort(IEnumerable<PendingAction> actions) =>
        actions.GroupBy(a => a.Key).Select(g => g.First())
            .OrderByDescending(a => a.Overdue).ThenBy(a => a.DueOn is null).ThenBy(a => a.DueOn).ThenBy(a => a.Key, StringComparer.Ordinal).ToList();

    /// <summary>
    /// Збирає сторінку джерела з частин за видами дій: кожна частина дає свої перші <paramref name="max"/> дій і справжні кількості;
    /// ліміт застосовується один раз, після об'єднання (а не на кожен вид окремо).
    /// </summary>
    public static PendingActionPage Merge(IEnumerable<(IEnumerable<PendingAction> Items, int Total, int Overdue)> parts, int max)
    {
        var list = parts.ToList();
        var items = Sort(list.SelectMany(p => p.Items)).Take(Math.Max(0, max)).ToList();
        return new PendingActionPage(items, list.Sum(p => p.Total), list.Sum(p => p.Overdue));
    }
}

/// <summary>
/// Порт «вхідних дій» (TDD кабінету керівника, зріз 1). Модуль реєструє реалізацію й сам перевіряє дозволи, область і тогли,
/// так само як відповідний ендпоінт дії: вхідні ніколи не показують більше, ніж користувач може відкрити. Реалізація не
/// посилається на споживача порту, тому нових ребер графа модулів порт не створює.
/// </summary>
public interface IPendingActionSource
{
    /// <summary>Назва модуля-джерела (фільтр «module» у вхідних).</summary>
    string Module { get; }

    /// <summary>
    /// Не більше <paramref name="max"/> перших дій поточного користувача (ліміт на джерело, не на вид дії) і справжні кількості;
    /// порожньо, якщо користувача немає чи немає прав.
    /// </summary>
    Task<PendingActionPage> ForCurrentUser(int max, CancellationToken ct);
}
