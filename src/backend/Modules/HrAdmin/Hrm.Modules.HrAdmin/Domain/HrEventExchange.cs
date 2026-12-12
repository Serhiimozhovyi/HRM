using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Platform.Domain;

namespace Hrm.Modules.HrAdmin.Domain;

// ---- Кадрові події, PR 3: журнал обмінів з 1С і DocNet і правила звірки з копією 1С (TDD «hr-events-orders», ADR-0011, ADR-0025) ----

public static class HrEventSystems
{
    public const string OneC = "onec";
    public const string DocNet = "docnet";

    public static readonly IReadOnlyList<string> All = [OneC, DocNet];

    /// <summary>Крок події, який обслуговує система (наказ у 1С — <c>onec</c>, підписання — <c>docnet</c>).</summary>
    public static string StepOf(string system) => system == DocNet ? HrEventSteps.DocNet : HrEventSteps.OneC;
}

public static class HrEventExchangeOperations
{
    public const string Export = "export";
    public const string Submit = "submit";
    public const string Poll = "poll";
    public const string Mark = "mark";
}

public static class HrEventExchangeStatuses
{
    public const string Ok = "ok";
    public const string Failed = "failed";
}

public static class HrEventPackageFormats
{
    public const string Xlsx = "xlsx";
    public const string Json = "json";

    public static readonly IReadOnlyList<string> All = [Xlsx, Json];
}

/// <summary>
/// Рядок журналу обмінів (ADR-0011): кожен експорт пакета, виклик адаптера (<c>submit</c>, <c>poll</c>) і пакетна позначка. Лише id, коди й зовнішній id —
/// без ПІБ, сум і номерів наказів. <see cref="EventId"/> — для дій над однією подією; пакетні дії мають null і список <see cref="EventIds"/>.
/// </summary>
public sealed class HrEventExchange : Entity
{
    public Guid? EventId { get; private set; }
    public Guid[] EventIds { get; private set; } = [];
    public string System { get; private set; } = "";
    public string Adapter { get; private set; } = "";
    public string Operation { get; private set; } = "";
    public string? Format { get; private set; }
    public string Status { get; private set; } = HrEventExchangeStatuses.Ok;
    public string? ErrorCode { get; private set; }
    public string? ExternalRef { get; private set; }
    public Guid? ByUserId { get; private set; }
    public DateTimeOffset At { get; private set; }

    private HrEventExchange() { }

    public HrEventExchange(
        IReadOnlyCollection<Guid> eventIds, bool single, string system, string adapter, string operation, string? format, string status, string? errorCode,
        string? externalRef, Guid? by, DateTimeOffset at)
    {
        EventIds = [.. eventIds.Distinct()];
        EventId = single && EventIds.Length == 1 ? EventIds[0] : null;
        System = system;
        Adapter = adapter;
        Operation = operation;
        Format = format;
        Status = status;
        ErrorCode = errorCode is { Length: > 64 } ? errorCode[..64] : errorCode;
        ExternalRef = externalRef is { Length: > 100 } ? externalRef[..100] : externalRef;
        ByUserId = by;
        At = at;
    }
}

/// <summary>Місце роботи з копії 1С для звірки: підрозділ, посада, дати й (для переведення) трудові відносини (без ПІБ і окладу).</summary>
public sealed record HrEventPlacementFact(Guid DepartmentId, Guid? PositionId, DateOnly StartDate, DateOnly? EndDate, Guid? EmploymentId = null);

/// <summary>Результат звірки: збіг (крок <c>confirm</c> закривається), розбіжність з кодом чи «зміни ще немає».</summary>
public sealed record HrEventReconcileResult(bool Matched, string? MismatchCode)
{
    public static readonly HrEventReconcileResult Match = new(true, null);
    public static readonly HrEventReconcileResult NotFound = new(false, null);
    public static HrEventReconcileResult Differs(string code) => new(false, code);
}

/// <summary>
/// Правила звірки з копією 1С (TDD «Звірка з копією 1С»). Чисті функції: факти з Org дає сервіс. Розбіжність — лише для змін у вікні ±60 днів від дати
/// події (давніші відносини й місця — це стан до події, а не її результат).
/// </summary>
public static class HrEventReconcile
{
    public const int WindowDays = 60;

    private static bool InWindow(DateOnly start, DateOnly date) => Math.Abs(start.DayNumber - date.DayNumber) <= WindowDays;

    /// <summary>Прийом: трудові відносини в підрозділі події з датою початку = дата події; інша дата в межах 60 днів — <c>date_differs</c>.</summary>
    public static HrEventReconcileResult Hire(DateOnly date, Guid departmentId, IEnumerable<HrEventPlacementFact> employments)
    {
        var own = employments.Where(e => e.DepartmentId == departmentId && InWindow(e.StartDate, date)).ToList();
        if (own.Any(e => e.StartDate == date)) return HrEventReconcileResult.Match;
        return own.Count > 0 ? HrEventReconcileResult.Differs(HrEventMismatchCodes.DateDiffers) : HrEventReconcileResult.NotFound;
    }

    /// <summary>
    /// Переведення: шукаємо місце, яке створило переведення, — у цільовому підрозділі з початком у вікні. Місце, що було до події (трудові відносини-джерело
    /// події, початі раніше за дату, чи місце, що закінчилось до дати), не рахується: переведення в межах того самого підрозділу не дає хибних розбіжностей.
    /// Збіг — цільова посада (якщо вказано) і дата початку = дата події. Місце з датою події на іншій посаді — <c>position_differs</c>; на цільовій посаді з
    /// іншою датою в межах 60 днів — <c>date_differs</c>; інша і посада, і дата — не результат цієї події (чекаємо).
    /// </summary>
    public static HrEventReconcileResult Transfer(
        DateOnly date, Guid targetDepartmentId, Guid? targetPositionId, IEnumerable<HrEventPlacementFact> placements, Guid? sourceEmploymentId = null)
    {
        bool Before(HrEventPlacementFact p) =>
            p.StartDate < date && ((p.EndDate is { } end && end < date) || (sourceEmploymentId is { } source && p.EmploymentId == source));
        var candidates = placements.Where(p => p.DepartmentId == targetDepartmentId && InWindow(p.StartDate, date) && !Before(p)).ToList();
        var samePosition = candidates.Where(p => targetPositionId is null || p.PositionId == targetPositionId).ToList();
        if (samePosition.Any(p => p.StartDate == date)) return HrEventReconcileResult.Match;
        if (candidates.Any(p => p.StartDate == date)) return HrEventReconcileResult.Differs(HrEventMismatchCodes.PositionDiffers);
        return samePosition.Count > 0 ? HrEventReconcileResult.Differs(HrEventMismatchCodes.DateDiffers) : HrEventReconcileResult.NotFound;
    }

    /// <summary>Звільнення: дата закінчення трудових відносин = останній день; інша дата — <c>date_differs</c>; дати ще немає — чекаємо.</summary>
    public static HrEventReconcileResult Dismissal(DateOnly date, DateOnly? endDate) => endDate switch
    {
        null => HrEventReconcileResult.NotFound,
        { } end when end == date => HrEventReconcileResult.Match,
        _ => HrEventReconcileResult.Differs(HrEventMismatchCodes.DateDiffers)
    };
}
