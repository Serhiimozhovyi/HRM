using Hrm.Platform.Domain;

namespace Hrm.Modules.Psychology.Domain;

/// <summary>
/// Чисті правила групових занять (зріз 3, без БД). Константи, які психологи навряд чи захочуть крутити без релізу, лежать тут, а не в
/// Settings (TDD «Не цілі», Q-218).
/// </summary>
public static class GroupRules
{
    /// <summary>Найбільша місткість заняття.</summary>
    public const int MaxCapacity = 200;

    /// <summary>Горизонт каталогу працівника, днів.</summary>
    public const int HorizonDays = 60;

    /// <summary>Найбільша довжина листа очікування.</summary>
    public const int WaitlistMax = 20;

    /// <summary>Кількість вільних місць показується працівнику, лише коли їх не більше за цей поріг.</summary>
    public const int SeatsShownBelow = 3;

    public const int MinDurationMinutes = 15;
    public const int MaxDurationMinutes = 8 * 60;
    public const int MaxExtraParticipants = 500;

    public const int TitleMax = 200;
    public const int DescriptionMax = 4000;
    public const int GoalMax = 1000;
    public const int HostNameMax = 200;
    public const int LocationMax = 300;
    public const int MeetingLinkMax = 1000;
    public const int AudienceMax = 100;

    /// <summary>Назва за замовчуванням: для сеансу БСТ — «Сеанс БСТ», для інших видів назву задає психолог.</summary>
    public static string? DefaultTitle(string kind) => kind == GroupKinds.Bst ? "Сеанс БСТ" : null;

    /// <summary>Анкета після заходу за замовчуванням увімкнена для всіх видів, крім сеансу БСТ (Q-214).</summary>
    public static bool DefaultFeedback(string kind) => kind != GroupKinds.Bst;

    /// <summary>Режим у DTO: місткість 1 — індивідуальний сеанс, інакше груповий.</summary>
    public static string Mode(int capacity) => capacity == 1 ? "individual" : "group";

    /// <summary>Початок у майбутньому, тривалість 15 хв … 8 год.</summary>
    public static void EnsureTimes(DateTimeOffset startsAt, DateTimeOffset endsAt, DateTimeOffset now)
    {
        if (startsAt <= now) throw new AppException("validation", "Початок заняття має бути в майбутньому.");
        var minutes = (endsAt - startsAt).TotalMinutes;
        if (minutes < MinDurationMinutes || minutes > MaxDurationMinutes)
            throw new AppException("validation", $"Тривалість заняття — від {MinDurationMinutes} хвилин до {MaxDurationMinutes / 60} годин.");
    }

    /// <summary>Місткість 1…<see cref="MaxCapacity"/>; для опублікованого заняття — не менше за зайняті місця (409 <c>capacity_below_taken</c>).</summary>
    public static void EnsureCapacity(int capacity, string status, int seatsTaken)
    {
        if (capacity is < 1 or > MaxCapacity) throw new AppException("validation", $"Місткість — від 1 до {MaxCapacity}.");
        if (status == GroupSessionStatuses.Published && capacity < seatsTaken)
            throw new AppException("capacity_below_taken", "Місткість не може бути меншою за кількість записаних учасників.", StatusCodes.Status409Conflict);
    }

    /// <summary>Формат і місце: для очного заняття місце обов'язкове (422 <c>location_required</c>).</summary>
    public static void EnsureFormat(string format, string? location)
    {
        if (!GroupFormats.IsValid(format)) throw new AppException("validation", "Формат заняття: in_person або online.");
        if (format == Formats.InPerson && string.IsNullOrWhiteSpace(location))
            throw new AppException("location_required", "Для очного заняття вкажіть місце проведення.");
    }

    /// <summary>Чи змінює правка час чи місце так, що учасникам і листу очікування треба повідомити про перенесення.</summary>
    public static bool IsReschedule(
        DateTimeOffset oldStart, DateTimeOffset oldEnd, string oldFormat, string? oldLocation,
        DateTimeOffset newStart, DateTimeOffset newEnd, string newFormat, string? newLocation) =>
        oldStart != newStart || oldEnd != newEnd || oldFormat != newFormat || !string.Equals(oldLocation, newLocation, StringComparison.Ordinal);
}
