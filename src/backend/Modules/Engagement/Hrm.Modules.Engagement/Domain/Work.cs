using Hrm.Platform.Domain;

namespace Hrm.Modules.Engagement.Domain;

/// <summary>Світлофор: зелений — за планом чи виконано, жовтий — під загрозою, червоний — прострочено чи не досягнуто, сірий — немає факту або скасовано.</summary>
public static class Lights
{
    public const string Green = "green";
    public const string Yellow = "yellow";
    public const string Red = "red";
    public const string Grey = "grey";
}

public static class PlanStatuses
{
    public const string Planned = "planned";
    public const string InProgress = "in_progress";
    public const string Done = "done";
    public const string Cancelled = "cancelled";
    public static readonly IReadOnlyList<string> All = [Planned, InProgress, Done, Cancelled];
}

/// <summary>Захід підрозділу за підсумками eNPS (БВ-5).</summary>
public sealed class PlanAction : Entity
{
    public const int TitleMax = 300;
    public const int DetailsMax = 2000;

    /// <summary>За скільки днів до строку захід, якого не почали, стає жовтим; розпочатий — вдвічі пізніше.</summary>
    public const int WarnDays = 14;

    public Guid DepartmentId { get; private set; }
    public string Title { get; private set; } = "";
    public string? Details { get; private set; }
    public Guid? OwnerPersonId { get; private set; }
    public DateOnly DueOn { get; private set; }
    public string Status { get; private set; } = PlanStatuses.Planned;
    public DateOnly? DoneOn { get; private set; }

    private PlanAction() { }

    public PlanAction(Guid departmentId) => DepartmentId = departmentId;

    public void Update(string title, string? details, Guid? ownerPersonId, DateOnly dueOn, string status, DateOnly today)
    {
        (Title, Details, OwnerPersonId, DueOn) = (title, details, ownerPersonId, dueOn);
        DoneOn = status == PlanStatuses.Done ? DoneOn ?? today : null;
        Status = status;
    }

    public string Light(DateOnly today) => LightOf(Status, DueOn, today);

    public static string LightOf(string status, DateOnly dueOn, DateOnly today) => status switch
    {
        PlanStatuses.Done => Lights.Green,
        PlanStatuses.Cancelled => Lights.Grey,
        _ when dueOn < today => Lights.Red,
        PlanStatuses.Planned when dueOn <= today.AddDays(WarnDays) => Lights.Yellow,
        PlanStatuses.InProgress when dueOn <= today.AddDays(WarnDays / 2) => Lights.Yellow,
        _ => Lights.Green
    };
}

public static class KpiDirections
{
    /// <summary>Що більше, то краще.</summary>
    public const string Up = "up";
    /// <summary>Що менше, то краще.</summary>
    public const string Down = "down";
}

/// <summary>Річний показник посади в підрозділі: ціль, вага і факт (БВ-5).</summary>
public sealed class KpiGoal : Entity
{
    public const int TitleMax = 300;
    public const int UnitMax = 30;
    public const int NoteMax = 1000;

    public int Year { get; private set; }
    public Guid DepartmentId { get; private set; }
    public Guid PositionId { get; private set; }
    public string Title { get; private set; } = "";
    public string Unit { get; private set; } = "";
    public string Direction { get; private set; } = KpiDirections.Up;
    public int Weight { get; private set; }
    public decimal Target { get; private set; }
    public decimal? Actual { get; private set; }
    public DateOnly? ActualOn { get; private set; }
    public string? Note { get; private set; }

    private KpiGoal() { }

    public KpiGoal(int year, Guid departmentId, Guid positionId) => (Year, DepartmentId, PositionId) = (year, departmentId, positionId);

    public void Update(string title, string unit, string direction, int weight, decimal target) =>
        (Title, Unit, Direction, Weight, Target) = (title, unit, direction, weight, target);

    public void SetActual(decimal? actual, string? note, DateOnly today) => (Actual, ActualOn, Note) = (actual, actual is null ? null : today, note);
}

public static class KpiRules
{
    public const int MaxPercent = 200;

    /// <summary>Виконання, %: для «більше — краще» факт/ціль, для «менше — краще» ціль/факт; від 0 до <see cref="MaxPercent"/>. Null — факту немає.</summary>
    public static decimal? Percent(string direction, decimal target, decimal? actual)
    {
        if (actual is not { } a) return null;
        var raw = direction == KpiDirections.Down ? (a <= 0 ? MaxPercent : target * 100 / a) : a * 100 / target;
        return Math.Round(Math.Clamp(raw, 0, MaxPercent), 1, MidpointRounding.AwayFromZero);
    }

    public static string Light(decimal? percent, int yellowFrom) =>
        percent is not { } p ? Lights.Grey : p >= 100 ? Lights.Green : p >= yellowFrom ? Lights.Yellow : Lights.Red;

    /// <summary>
    /// Підсумок посади за вагами серед показників з фактом. Кожен показник дає не більше 100 %: перевиконання одного не перекриває провал іншого.
    /// </summary>
    public static decimal? Total(IEnumerable<(int Weight, decimal? Percent)> goals)
    {
        var known = goals.Where(g => g.Percent is not null).ToList();
        var weight = known.Sum(g => g.Weight);
        return weight == 0 ? null : Math.Round(known.Sum(g => g.Weight * Math.Min(100m, g.Percent!.Value)) / weight, 1, MidpointRounding.AwayFromZero);
    }
}

public static class AgendaKinds
{
    public const string Meeting = "meeting";
    public const string Task = "task";
}

/// <summary>Зустріч або задача в особистому календарі. Бачить лише власник; нотатки зашифровано, у журнал змін запис не потрапляє.</summary>
public sealed class AgendaItem : Entity
{
    public const int TitleMax = 200;
    public const int PlaceMax = 200;
    public const int NotesMax = 5000;

    public Guid UserId { get; private set; }
    public string Kind { get; private set; } = AgendaKinds.Meeting;
    [Sensitive] public string Title { get; private set; } = "";
    /// <summary>Початок зустрічі або строк задачі.</summary>
    public DateTimeOffset StartsAt { get; private set; }
    public DateTimeOffset? EndsAt { get; private set; }
    [Sensitive] public string? Place { get; private set; }
    [Sensitive] public string Notes { get; private set; } = "";
    public DateTimeOffset? DoneAt { get; private set; }
    /// <summary>За скільки хвилин нагадати; null — не нагадувати.</summary>
    public int? RemindMinutes { get; private set; }
    public DateTimeOffset? RemindAt { get; private set; }

    private AgendaItem() { }

    public AgendaItem(Guid userId) => UserId = userId;

    public void Update(string kind, string title, DateTimeOffset startsAt, DateTimeOffset? endsAt, string? place, string notes, int? remindMinutes, DateTimeOffset now)
    {
        (Kind, Title, StartsAt, EndsAt, Place, Notes, RemindMinutes) = (kind, title, startsAt, endsAt, place, notes, remindMinutes);
        // Подію в минулому або з пропущеним нагадуванням не сповіщаємо заднім числом.
        RemindAt = remindMinutes is { } m && startsAt.AddMinutes(-m) > now ? startsAt.AddMinutes(-m) : null;
    }

    public void SetDone(bool done, DateTimeOffset now) => DoneAt = done ? DoneAt ?? now : null;

    /// <summary>Нагадує один раз; виконане чи вже минуле пропускає.</summary>
    public void Remind(DateTimeOffset now)
    {
        RemindAt = null;
        if (DoneAt is null && StartsAt >= now.AddHours(-1)) Raise(new Contracts.AgendaReminder(Id, UserId, Kind, StartsAt));
    }
}
