namespace Hrm.Modules.HrAdmin.Contracts.VeteransFeed;

/// <summary>
/// Стрічка статусу служби для модуля Veterans (ADR-0020): зміни <c>mobilized</c> і <c>demobilized</c> з <c>hradmin.military_change</c> у порядку <c>(at, id)</c>.
/// Єдиний споживач — Veterans (архітектурний тест). Жодних інших військових полів: ні ТЦК, ні бронювання, ні облікового статусу, ні реквізитів, ні підрозділу.
/// Кожна сторінка з даними спершу пишеться в <c>audit.access_log</c> (<c>military_record</c>, <c>feed_read</c>), потім повертається (fail-closed).
/// Без тоглу <c>hr-military</c> (і висновку юриста) сторінка порожня, а курсор не рухається.
/// </summary>
public interface IMilitaryServiceFeed
{
    /// <summary>Зміни статусу служби після курсора (<c>null</c> — від початку журналу), не більше <paramref name="take"/> (1…500).</summary>
    Task<MilitaryServicePage> ListServiceChanges(string? cursor, int take, CancellationToken ct = default);

    /// <summary>
    /// Непрозорий курсор, що стоїть на моменті <paramref name="since"/>: перший запуск споживача читає лише зміни після нього (<c>lookback</c>).
    /// Даних не читає й у журнал доступу нічого не пише.
    /// </summary>
    string CursorAt(DateTimeOffset since);
}

/// <summary>Одна зміна: <c>Change</c> — лише <c>mobilized</c> або <c>demobilized</c>; <c>ChangedOn</c> — дата мобілізації чи демобілізації (або день запису зміни).</summary>
public sealed record MilitaryServiceChange(Guid ChangeId, Guid PersonId, string Change, DateOnly ChangedOn);

/// <summary><c>NextCursor</c> — позиція після останньої зміни сторінки; для порожньої сторінки — переданий курсор (позиція не змінюється).</summary>
public sealed record MilitaryServicePage(IReadOnlyList<MilitaryServiceChange> Items, string? NextCursor);

/// <summary>Значення <see cref="MilitaryServiceChange.Change"/>.</summary>
public static class MilitaryServiceChanges
{
    public const string Mobilized = "mobilized";
    public const string Demobilized = "demobilized";
}
