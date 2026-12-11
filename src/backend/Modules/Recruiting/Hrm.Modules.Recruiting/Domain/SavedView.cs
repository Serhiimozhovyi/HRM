using Hrm.Platform.Domain;

namespace Hrm.Modules.Recruiting.Domain;

public static class ViewLists
{
    public const string Candidates = "candidates";
}

/// <summary>
/// Особистий вид списку (TDD «API для інтерфейсу найму»): фільтр, сортування й колонки. Пошуковий текст у вид не потрапляє
/// (це ПД). Спільні види — відкладено (Q-113): таблиця вже має власника.
/// </summary>
public sealed class SavedView : Entity
{
    public Guid OwnerUserId { get; private set; }
    public string ListKey { get; private set; } = ViewLists.Candidates;
    public string Name { get; private set; } = "";

    /// <summary>Серіалізований <c>CandidateFilter</c> (без <c>q</c>).</summary>
    public string FilterJson { get; private set; } = "{}";
    public string SortJson { get; private set; } = "{}";
    public string ColumnsJson { get; private set; } = "[]";
    public bool IsDefault { get; private set; }
    public int SortOrder { get; private set; }

    private SavedView() { }

    public SavedView(Guid ownerUserId, string name, string filterJson, string sortJson, string columnsJson, bool isDefault, int sortOrder)
    {
        OwnerUserId = ownerUserId;
        Name = name;
        FilterJson = filterJson;
        SortJson = sortJson;
        ColumnsJson = columnsJson;
        IsDefault = isDefault;
        SortOrder = sortOrder;
    }

    public void Replace(string name, string filterJson, string sortJson, string columnsJson, bool isDefault)
    {
        Name = name;
        FilterJson = filterJson;
        SortJson = sortJson;
        ColumnsJson = columnsJson;
        IsDefault = isDefault;
    }

    public void ClearDefault() => IsDefault = false;
}
