namespace Hrm.Modules.Org.Contracts;

public static class OrgFeatureKeys
{
    /// <summary>Табель понаднормових: завантаження, HR-метрика й ознака вигорання (Q-325). Вимкнено — даних немає ніде.</summary>
    public const string Overtime = "org.overtime";
}

/// <summary>Години понад норму трудових відносин за місяць — для знімка HR-метрик.</summary>
public sealed record EmploymentOvertime(Guid EmploymentId, decimal Hours);

/// <summary>Понаднормові підрозділу за місяць (різні особи): <see cref="People"/> — є в табелі, <see cref="Above"/> — з них понад поріг годин. Без імен і годин.</summary>
public sealed record DepartmentOvertime(Guid DepartmentId, int People, int Above);

public sealed record OvertimeOverview(DateOnly Month, IReadOnlyList<DepartmentOvertime> Items);

/// <summary>Понаднормові з табеля. Прав не перевіряє: викликач передає перевірені підрозділи. З вимкненим тоглом <c>org.overtime</c> — порожньо.</summary>
public interface IOvertimeFacts
{
    /// <summary>Усі рядки місяця (перше число).</summary>
    Task<IReadOnlyList<EmploymentOvertime>> ListMonth(DateOnly month, CancellationToken ct = default);

    /// <summary>
    /// Власні працівники підрозділів (без підпорядкованих), активні на <paramref name="today"/>, за останній завантажений місяць; кілька відносин особи в
    /// підрозділі додаються. null — табеля за останні три місяці немає.
    /// </summary>
    Task<OvertimeOverview?> GetOverview(IReadOnlyCollection<Guid> departmentIds, decimal hoursAbove, DateOnly today, CancellationToken ct = default);
}

/// <summary>Фонові задачі табеля для Worker.</summary>
public interface IOvertimeJobs
{
    /// <summary>Табель за три завершені місяці через порт; без адаптера в конфігурації — нічого. true — застосовано.</summary>
    Task<bool> Sync(CancellationToken ct = default);

    /// <summary>Видаляє години, старіші за <c>org.absence-retention-months</c>.</summary>
    Task<int> PurgeExpired(CancellationToken ct = default);
}
