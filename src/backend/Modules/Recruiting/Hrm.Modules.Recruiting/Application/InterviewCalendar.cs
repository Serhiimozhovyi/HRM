using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Modules.Recruiting.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.Recruiting.Application;

// Календар Outlook для співбесід (БВ-14, Q-361, ADR-0036): порт ICalendarProvider (ADR-0011), адаптери manual і stub.
// Справжній адаптер Microsoft Graph додається після доступу до Microsoft 365; імена полів порту відповідають його операціям.

/// <summary>Зайнятий проміжок з календаря; ні теми, ні учасників зустрічі HRM не запитує.</summary>
public sealed record CalendarBusy(string Email, DateTimeOffset StartsAt, DateTimeOffset EndsAt);

/// <summary>Зустріч для календаря. <see cref="Key"/> — id співбесіди: повторне створення з тим самим ключем не робить другої зустрічі.</summary>
public sealed record CalendarMeeting(
    Guid Key, string? EventId, string Subject, string? Location, DateTimeOffset StartsAt, DateTimeOffset EndsAt, IReadOnlyList<string> Attendees, bool Online);

public sealed record CalendarMeetingRef(string EventId, string? JoinUrl);

internal interface ICalendarProvider
{
    string Name { get; }

    /// <summary>Зайнятість за поштами (Graph: <c>getSchedule</c>).</summary>
    Task<IReadOnlyList<CalendarBusy>> Busy(IReadOnlyCollection<string> emails, DateTimeOffset from, DateTimeOffset to, CancellationToken ct);

    /// <summary>Створює зустріч або змінює наявну (Graph: <c>POST</c> чи <c>PATCH events</c>); запрошення учасникам надсилає сам календар.</summary>
    Task<CalendarMeetingRef> Save(CalendarMeeting meeting, CancellationToken ct);

    /// <summary>Скасовує зустріч (Graph: <c>events/{id}/cancel</c>); уже скасована — не помилка.</summary>
    Task Cancel(string eventId, CancellationToken ct);
}

/// <summary>Без календаря: зайнятість лише з HRM, посилання вставляє рекрутер, учасник додає подію файлом.</summary>
internal sealed class ManualCalendarProvider : ICalendarProvider
{
    public string Name => InterviewCalendarAdapters.Manual;
    public Task<IReadOnlyList<CalendarBusy>> Busy(IReadOnlyCollection<string> emails, DateTimeOffset from, DateTimeOffset to, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<CalendarBusy>>([]);
    public Task<CalendarMeetingRef> Save(CalendarMeeting meeting, CancellationToken ct) => throw new NotSupportedException("Календар не підключено.");
    public Task Cancel(string eventId, CancellationToken ct) => throw new NotSupportedException("Календар не підключено.");
}

/// <summary>
/// Заглушка Outlook (лише Local, CI, Testing і з <c>AllowStub=true</c>): у кожної пошти щобудня одна вигадана година зайнятості, посилання вигадане,
/// назовні нічого не йде. Пошта, що починається з <c>calendar-fail</c>, імітує збій сервісу.
/// </summary>
internal sealed class StubCalendarProvider : ICalendarProvider
{
    private const string FailPrefix = "calendar-fail";
    public string Name => InterviewCalendarAdapters.Stub;

    /// <summary>Година (за Києвом), о якій пошта зайнята: 10–15, стала для тієї самої пошти.</summary>
    public static int BusyHour(string email) => 10 + email.ToLowerInvariant().Sum(c => c) % 6;

    public Task<IReadOnlyList<CalendarBusy>> Busy(IReadOnlyCollection<string> emails, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        Check(emails);
        var result = new List<CalendarBusy>();
        for (var day = KyivCalendar.DateOf(from); KyivCalendar.StartOf(day) < to; day = day.AddDays(1))
        {
            if (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            result.AddRange(emails.Select(e => new CalendarBusy(e, KyivCalendar.At(day, BusyHour(e) * 60), KyivCalendar.At(day, BusyHour(e) * 60 + 60))));
        }
        return Task.FromResult<IReadOnlyList<CalendarBusy>>(result);
    }

    public Task<CalendarMeetingRef> Save(CalendarMeeting meeting, CancellationToken ct)
    {
        Check(meeting.Attendees);
        return Task.FromResult(new CalendarMeetingRef(meeting.EventId ?? $"STUB-{meeting.Key:N}", meeting.Online ? $"https://teams.example.com/stub/{meeting.Key:N}" : null));
    }

    public Task Cancel(string eventId, CancellationToken ct) => Task.CompletedTask;

    private static void Check(IEnumerable<string> emails)
    {
        if (emails.Any(e => e.StartsWith(FailPrefix, StringComparison.OrdinalIgnoreCase))) throw new HttpRequestException("Заглушка календаря: вигаданий збій.");
    }
}

/// <summary>Вибір адаптера — лише конфігурація (<c>Recruiting:Calendar:Adapter</c>, типово <c>manual</c>).</summary>
public static class InterviewCalendarAdapters
{
    public const string Manual = "manual";
    public const string Stub = "stub";

    /// <summary>Зарезервовано для Microsoft Graph: поки не реалізовано, хост з ним не стартує.</summary>
    public const string Outlook = "outlook";
    public const string AdapterKey = "Recruiting:Calendar:Adapter";
    public const string AllowStubKey = "Recruiting:Calendar:AllowStub";
    public static readonly IReadOnlyList<string> StubEnvironments = ["Local", "CI", "Testing"];

    public static string Configured(IConfiguration configuration)
    {
        var value = (configuration[AdapterKey] ?? "").Trim().ToLowerInvariant();
        return value.Length == 0 ? Manual : value;
    }

    /// <summary>Помилка конфігурації; null — гаразд. Вигадані зустрічі й посилання не повинні потрапити в робоче середовище.</summary>
    public static string? Error(IConfiguration configuration, string environment) => Configured(configuration) switch
    {
        Manual => null,
        Stub when string.Equals(configuration[AllowStubKey]?.Trim(), "true", StringComparison.OrdinalIgnoreCase)
                  && StubEnvironments.Contains(environment, StringComparer.OrdinalIgnoreCase) => null,
        Stub => $"{AdapterKey}=stub дозволено лише в середовищах {string.Join(", ", StubEnvironments)} і з {AllowStubKey}=true.",
        Outlook => $"{AdapterKey}=outlook: адаптер Microsoft Graph ще не реалізовано, чекаємо доступу до Microsoft 365 (Q-361).",
        var other => $"{AdapterKey}: невідомий адаптер «{other}» (manual або stub)."
    };
}

internal sealed class InterviewCalendarStartupCheck(IConfiguration configuration, IHostEnvironment environment) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) =>
        InterviewCalendarAdapters.Error(configuration, environment.EnvironmentName) is { } error ? throw new InvalidOperationException(error) : Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Без підключеного календаря тогл <c>recruiting.outlook</c> не вмикається (409).</summary>
internal sealed class InterviewCalendarGuard(ICalendarProvider provider) : IFeatureGuard
{
    public Task EnsureCanEnable(string key, CancellationToken ct = default) =>
        key == RecruitingFeatureKeys.Outlook && provider.Name == InterviewCalendarAdapters.Manual
            ? throw new AppException("calendar_not_connected", "Календар Outlook ще не підключено: потрібен доступ до Microsoft 365.", 409)
            : Task.CompletedTask;
}

/// <summary>Зайнятість учасників у календарі. <see cref="Unavailable"/> — календар не відповів; <see cref="Unknown"/> — люди без пошти в HRM.</summary>
internal sealed record CalendarSnapshot(bool On, bool Unavailable, IReadOnlyList<BusyInterval> Busy, IReadOnlyList<string> Unknown)
{
    public static readonly CalendarSnapshot Off = new(false, false, [], []);
}

internal sealed class InterviewCalendar(
    ICalendarProvider provider, IFeatureToggles toggles, IAccessDirectory access, RecruitingDbContext db, ILogger<InterviewCalendar> logger)
{
    /// <summary>Тогл міг лишитися ввімкненим після зміни конфігурації, тож без адаптера календар поводиться як вимкнений.</summary>
    public async Task<bool> IsOn(CancellationToken ct) =>
        provider.Name != InterviewCalendarAdapters.Manual && await toggles.IsEnabled(RecruitingFeatureKeys.Outlook, ct);

    /// <summary>Викликати поза замком планування: це запит до зовнішнього сервісу. Збій календаря не зупиняє планування.</summary>
    public async Task<CalendarSnapshot> Snapshot(IReadOnlyCollection<Guid> userIds, DateOnly from, DateOnly to, Guid? except, CancellationToken ct)
    {
        if (userIds.Count == 0 || !await IsOn(ct)) return CalendarSnapshot.Off;
        var users = await access.GetUsers(userIds, ct);
        var unknown = users.Where(u => string.IsNullOrWhiteSpace(u.Email)).Select(u => u.Name).ToList();
        var byEmail = users.Where(u => !string.IsNullOrWhiteSpace(u.Email)).ToLookup(u => u.Email!, u => u.UserId, StringComparer.OrdinalIgnoreCase);
        if (byEmail.Count == 0) return new CalendarSnapshot(true, false, [], unknown);
        try
        {
            var busy = await provider.Busy([.. byEmail.Select(g => g.Key)], KyivCalendar.StartOf(from), KyivCalendar.StartOf(to.AddDays(1)), ct);
            // Співбесіда, яку переносять, сама стоїть у календарі учасників: свій старий час не заважає.
            var own = except is null ? null : await db.Interviews.AsNoTracking().Where(i => i.Id == except && i.CalendarEventId != null)
                .Select(i => new { i.StartsAt, i.EndsAt }).FirstOrDefaultAsync(ct);
            return new CalendarSnapshot(true, false,
                [.. busy.Where(b => own is null || b.StartsAt != own.StartsAt || b.EndsAt != own.EndsAt)
                    .SelectMany(b => byEmail[b.Email].Select(id => new BusyInterval(id, b.StartsAt, b.EndsAt, false, true)))], unknown);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Календар {Adapter} не відповів на запит зайнятості: {Error}", provider.Name, ex.GetType().Name);
            return new CalendarSnapshot(true, true, [], unknown);
        }
    }

    public Task<CalendarSnapshot> Snapshot(InterviewInput input, Guid? except, CancellationToken ct) =>
        Snapshot(input.ParticipantIds, KyivCalendar.DateOf(input.StartsAt), KyivCalendar.DateOf(input.EndsAt), except, ct);

    /// <summary>Передає співбесіду в календар і лише потім дозволяє сповіщення: так у листі вже є посилання на зустріч. Збій не лишає людей без сповіщення.</summary>
    public async Task Sync(InterviewCalendarRequested evt, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Рядок під замком: скасування чи перенесення під час запиту до календаря дочекається його результату.
        var interview = await db.Interviews.FromSql($"select *, xmin from recruit.interview where id = {evt.InterviewId} for update").FirstOrDefaultAsync(ct);
        // Пізніша зміна або повторна доставка: про чинний стан скаже інша подія.
        if (interview is null || interview.Sequence != evt.Sequence || interview.CalendarStatus != InterviewCalendarStatuses.Pending) return;
        try
        {
            if (evt.Change == InterviewChanges.Cancelled)
            {
                if (interview.CalendarEventId is { } existing) await provider.Cancel(existing, ct);
                interview.CalendarDone(null, null, evt.Change, evt.RemovedUserIds);
            }
            else
            {
                var saved = await provider.Save(await Meeting(interview, ct), ct);
                interview.CalendarDone(saved.EventId, saved.JoinUrl, evt.Change, evt.RemovedUserIds);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Календар {Adapter} не прийняв співбесіду {InterviewId}: {Error}", provider.Name, interview.Id, ex.GetType().Name);
            interview.CalendarFailed(evt.Change, evt.RemovedUserIds);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>У календар іде лише потрібне для зустрічі: кандидат, вакансія, час, місце. Внутрішньої примітки там немає, кандидата не запрошуємо.</summary>
    private async Task<CalendarMeeting> Meeting(Interview interview, CancellationToken ct)
    {
        var about = await (from a in db.Applications.AsNoTracking()
                           join c in db.Candidates.AsNoTracking() on a.CandidateId equals c.Id
                           join v in db.Vacancies.AsNoTracking() on a.VacancyId equals v.Id
                           where a.Id == interview.ApplicationId
                           select new { c.FullName, v.Title }).FirstAsync(ct);
        var ids = await db.InterviewParticipants.AsNoTracking().Where(p => p.InterviewId == interview.Id).Select(p => p.UserId).ToListAsync(ct);
        if (interview.OrganizerUserId is { } organizer) ids.Add(organizer);
        var emails = (await access.GetActiveUsers([.. ids.Distinct()], ct)).Select(u => u.Email).OfType<string>().Where(e => e.Trim().Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return new CalendarMeeting(interview.Id, interview.CalendarEventId, $"Співбесіда: {about.FullName}, {about.Title}", interview.Place,
            interview.StartsAt, interview.EndsAt, emails, interview.Format == InterviewFormats.Online);
    }
}

internal sealed class InterviewCalendarSyncHandler(InterviewCalendar calendar) : IIntegrationEventHandler<InterviewCalendarRequested>
{
    public Task Handle(InterviewCalendarRequested evt, CancellationToken ct) => calendar.Sync(evt, ct);
}
