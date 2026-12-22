namespace Hrm.Modules.Onboarding.Application;

/// <summary>Пошук справи за частиною ПІБ (параметр <c>q</c> списків): без урахування регістру, спецсимволи LIKE — звичайні літери.</summary>
internal static class NameSearch
{
    public const int MaxLength = 100;

    /// <summary>Шаблон для ILIKE; <c>null</c> — шукати нічого.</summary>
    public static string? Pattern(string? q)
    {
        var term = q?.Trim();
        if (string.IsNullOrEmpty(term)) return null;
        if (term.Length > MaxLength) term = term[..MaxLength];
        return "%" + term.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
    }
}
