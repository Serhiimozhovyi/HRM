using Hrm.Platform.Domain;

namespace Hrm.Modules.Development.Domain;

/// <summary>
/// Оцінка заходу учасником (БВ-3): 1–5 і необов'язковий коментар. Особа потрібна лише для «один учасник, одна оцінка»: API її нікому, крім самого автора, не
/// віддає, у журнал змін рядок не потрапляє.
/// </summary>
public sealed class EventRating : Entity
{
    public Guid EventId { get; private set; }
    public Guid PersonId { get; private set; }
    [Sensitive] public int Stars { get; private set; }
    /// <summary>Шифротекст.</summary>
    [Sensitive] public string Comment { get; private set; } = "";
    public DateTimeOffset RatedAt { get; private set; }

    private EventRating() { }

    public EventRating(Guid eventId, Guid personId)
    {
        EventId = eventId;
        PersonId = personId;
    }

    public void Set(int stars, string comment, DateTimeOffset now)
    {
        Stars = stars;
        Comment = comment;
        RatedAt = now;
    }
}

/// <summary>Правила показу оцінок (БВ-3) без доступу до даних.</summary>
public static class RatingRules
{
    public const int MinStars = 1;
    public const int MaxStars = 5;
    public const int MaxComment = 1000;

    /// <summary>Нижче за це середнє й коментарі не показуються ніколи: одну чи дві оцінки легко приписати людині.</summary>
    public const int MinCountFloor = 3;

    public static decimal? Average(int sum, int count, int min) => count < min || count == 0 ? null : Math.Round((decimal)sum / count, 1, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Середнє виду навчання. Якщо поза показаними заходами лишається 1…min−1 оцінок, середнього немає: інакше приховане обчислювалось би відніманням.
    /// </summary>
    public static decimal? TypeAverage(IReadOnlyCollection<(int Sum, int Count)> events, int min)
    {
        var hidden = events.Where(e => e.Count < min).Sum(e => e.Count);
        return hidden > 0 && hidden < min ? null : Average(events.Sum(e => e.Sum), events.Sum(e => e.Count), min);
    }
}
