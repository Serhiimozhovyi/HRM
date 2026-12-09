namespace Hrm.Modules.Audit.Contracts;

/// <summary>Дія в журналі доступу до персональних даних.</summary>
public static class AccessActions
{
    public const string View = "view";
    public const string Download = "download";
    public const string Export = "export";
}

/// <summary>
/// Журнал доступу (хто що переглянув, завантажив чи вивантажив): окремо від audit.change_log, лише на вставку.
/// Користувач і IP беруться з поточного запиту; без запиту — «system».
/// </summary>
public interface IAccessLog
{
    Task Record(string entityType, Guid entityId, string action, CancellationToken ct = default);
}

/// <summary>Маркер збірки для тестів меж модулів.</summary>
public static class AssemblyMarker;
