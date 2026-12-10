namespace Hrm.Modules.Org.Application;

/// <summary>Налаштування строкових умов (Settings, ADR-0006): значення за замовчуванням у коді дублюються міграцією Settings.</summary>
public static class OrgTermSettings
{
    /// <summary>Масове видалення: більше за цю кількість строкових умов за один файл потребує підтвердження.</summary>
    public const string DeleteMaxRows = "org.term-delete-max-rows";
    public const int DefaultDeleteMaxRows = 200;

    /// <summary>Масове видалення: більше за цю частку (%) наявних умов джерела потребує підтвердження (від 10 рядків).</summary>
    public const string DeleteMaxPercent = "org.term-delete-max-percent";
    public const int DefaultDeleteMaxPercent = 20;
}
