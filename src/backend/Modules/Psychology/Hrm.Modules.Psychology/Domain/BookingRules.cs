using Hrm.Platform.Domain;

namespace Hrm.Modules.Psychology.Domain;

/// <summary>Налаштування Settings <c>psych.booking.*</c>.</summary>
public sealed record BookingLimits(int HorizonDays, int MinLeadHours, int CancelMinHours, int MaxActive)
{
    public static readonly BookingLimits Default = new(30, 2, 2, 2);
}

/// <summary>Чисті правила запису (без БД): межі часу, формат, ліміти, перенесення, тип звернення.</summary>
public static class BookingRules
{
    public static void EnsureBookable(DateTimeOffset slotStart, DateTimeOffset now, BookingLimits limits)
    {
        if (slotStart < now.AddHours(limits.MinLeadHours))
            throw new AppException("too_late", $"Записатися можна не пізніше ніж за {limits.MinLeadHours} год до початку.");
        if (slotStart > now.AddDays(limits.HorizonDays))
            throw new AppException("outside_horizon", $"Записатися можна не далі ніж на {limits.HorizonDays} днів уперед.");
    }

    public static void EnsureFormat(IReadOnlyCollection<string> slotFormats, IReadOnlyCollection<string> staffFormats, string format)
    {
        if (!Formats.IsValid(format) || !slotFormats.Contains(format) || !staffFormats.Contains(format))
            throw new AppException("format_not_offered", "Цей формат у вибраний час не пропонується.");
    }

    public static void EnsureActiveLimit(int activeBookings, int max)
    {
        if (activeBookings >= max)
            throw new AppException("too_many_active", $"Одночасно можна мати не більше {max} активних записів.", StatusCodes.Status429TooManyRequests);
    }

    /// <summary>Скасування й перенесення працівником — не пізніше ніж за <paramref name="minHours"/> до початку.</summary>
    public static void EnsureCanChange(DateTimeOffset start, DateTimeOffset now, int minHours)
    {
        if (start - now < TimeSpan.FromHours(minHours))
            throw new AppException("too_late_to_change", "Змінити запис уже не можна: зверніться до психолога напряму.");
    }

    public static string DefaultVisitType(bool hasFinalConsultation) =>
        hasFinalConsultation ? VisitTypes.Repeat : VisitTypes.Primary;

    public static readonly TimeZoneInfo Kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    public static DateOnly KyivDate(DateTimeOffset moment) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(moment, Kyiv).DateTime);

    public static string KyivDateText(DateTimeOffset moment) => TimeZoneInfo.ConvertTime(moment, Kyiv).ToString("dd.MM.yyyy");

    public static string KyivTimeText(DateTimeOffset moment) => TimeZoneInfo.ConvertTime(moment, Kyiv).ToString("HH:mm");

    /// <summary>
    /// Розгортає тижневий шаблон слотів: дні тижня (1 = пн … 7 = нд), період дат (за Києвом), часи: <c>HH:mm</c> — початок одного слота
    /// тривалістю <paramref name="durationMin"/>, <c>HH:mm-HH:mm</c> — послідовні слоти цієї тривалості в проміжку. Слоти в минулому
    /// й у «пропущену» літню годину відкидаються. Результат у UTC.
    /// </summary>
    public static IReadOnlyList<(DateTimeOffset Start, DateTimeOffset End)> ExpandPattern(
        IReadOnlyCollection<int> weekdays, DateOnly from, DateOnly to, IReadOnlyCollection<string> times, int durationMin, DateTimeOffset now,
        int maxSlots = 2000)
    {
        if (durationMin is < 10 or > 240) throw new AppException("validation", "Тривалість слота — від 10 до 240 хвилин.");
        if (to < from) throw new AppException("validation", "Кінець періоду раніше за початок.");
        if (to.DayNumber - from.DayNumber > 366) throw new AppException("validation", "Період шаблону — не довше року.");
        if (weekdays.Count == 0 || weekdays.Any(d => d is < 1 or > 7)) throw new AppException("validation", "Дні тижня: числа від 1 (пн) до 7 (нд).");
        if (times.Count == 0) throw new AppException("validation", "Вкажіть час початку слотів.");

        var starts = new List<TimeOnly>();
        foreach (var raw in times)
        {
            var parts = raw.Split('-', 2, StringSplitOptions.TrimEntries);
            if (!TimeOnly.TryParseExact(parts[0], "HH:mm", out var first))
                throw new AppException("validation", $"Некоректний час «{raw}»: очікується HH:mm або HH:mm-HH:mm.");
            if (parts.Length == 1) { starts.Add(first); continue; }
            if (!TimeOnly.TryParseExact(parts[1], "HH:mm", out var last) || last <= first)
                throw new AppException("validation", $"Некоректний проміжок «{raw}».");
            for (var t = first; t.AddMinutes(durationMin) <= last && t.AddMinutes(durationMin) > t; t = t.AddMinutes(durationMin)) starts.Add(t);
        }

        var result = new SortedSet<(DateTimeOffset, DateTimeOffset)>();
        for (var day = from; day <= to; day = day.AddDays(1))
        {
            var iso = day.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)day.DayOfWeek;
            if (!weekdays.Contains(iso)) continue;
            foreach (var time in starts.Distinct())
            {
                var local = day.ToDateTime(time);
                if (Kyiv.IsInvalidTime(local)) continue;
                var start = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, Kyiv), TimeSpan.Zero);
                if (start <= now) continue;
                result.Add((start, start.AddMinutes(durationMin)));
                if (result.Count > maxSlots) throw new AppException("validation", $"Шаблон дає понад {maxSlots} слотів.");
            }
        }
        return result.ToList();
    }
}

/// <summary>Поріг агрегатів (БВ-9, БВ-10): показник за групою менше за мінімум не показується.</summary>
public static class AggregateThreshold
{
    public static bool Suppressed(int distinctClients, int minGroup) => distinctClients < minGroup;

    /// <summary>Початок періоду: місяць — 1-ше число, квартал — 1 січня/квітня/липня/жовтня, рік — 1 січня.</summary>
    public static (DateOnly From, DateOnly To) Period(string period, DateOnly anchor)
    {
        var from = period switch
        {
            "month" => new DateOnly(anchor.Year, anchor.Month, 1),
            "quarter" => new DateOnly(anchor.Year, (anchor.Month - 1) / 3 * 3 + 1, 1),
            "year" => new DateOnly(anchor.Year, 1, 1),
            _ => throw new AppException("validation", "Період: month, quarter або year.")
        };
        var to = period switch { "month" => from.AddMonths(1), "quarter" => from.AddMonths(3), _ => from.AddYears(1) };
        return (from, to);
    }
}
