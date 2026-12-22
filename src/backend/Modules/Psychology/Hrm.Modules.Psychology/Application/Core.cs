using Hrm.Modules.Psychology.Domain;
using Hrm.Modules.Psychology.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Persistence;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Hrm.Modules.Psychology.Application;

/// <summary>Налаштування Settings (ADR-0006) з типовими значеннями TDD; кожне читається на момент використання.</summary>
public sealed class PsychSettings(ISettings settings, ILogger<PsychSettings> log)
{
    public const string HorizonDays = "psych.booking.horizon-days";
    public const string MinLeadHours = "psych.booking.min-lead-hours";
    public const string CancelMinHours = "psych.booking.cancel-min-hours";
    public const string MaxActive = "psych.booking.max-active";
    public const string SlotDefaultMinutes = "psych.slot.default-minutes";
    public const string ReminderOffsets = "psych.reminder.offsets-minutes";
    public const string StaffDayTimeKey = "psych.reminder.staff-time";
    public const string DefaultStaffDayTime = "08:00";
    public const string StatsMinGroup = "psych.stats.min-group";
    public const string RetentionYears = "psych.retention.years";
    public const string RetentionNoticeDays = "psych.retention.notice-days";
    public const string CancelledRetentionDays = "psych.cancelled-booking-retention-days";
    public const string ConsentVersionKey = "psych.consent-version";
    public const string CandidateConsentVersionKey = "psych.candidate-consent-version";
    public const string QueueMaxKey = "psych.assessments.queue-max";
    public const string DraftRetentionDaysKey = "psych.assessments.draft-retention-days";
    public const int DefaultQueueMax = 200;
    public const string ReportExportsPerHourKey = "psych.reports.export-per-hour";

    /// <summary>Скільки звітів користувач може вивантажити за годину: 1…1000, типово 20.</summary>
    public async Task<int> ReportExportsPerHour(CancellationToken ct) => Math.Clamp(await settings.Get(ReportExportsPerHourKey, 20, ct), 1, 1000);

    // Групові заходи (TDD «Психологія, зріз 3»). Решта ключів зрізу (offer-hours, feedback-*, retention) читають PR 2–5.
    public const string GroupsMaxCapacityKey = "psych.groups.max-capacity";
    public const string GroupsOfferHoursKey = "psych.groups.offer-hours";
    public const string GroupsCancelMinHoursKey = "psych.groups.cancel-min-hours";
    public const string GroupsFeedbackDaysKey = "psych.groups.feedback-days";
    public const string GroupsFeedbackFlushHoursKey = "psych.groups.feedback-flush-hours";
    public const string GroupsFeedbackCommentsMinKey = "psych.groups.feedback-comments-min";
    public const string GroupsRetentionYearsKey = "psych.groups.retention-years";
    public const string GroupsDraftRetentionDaysKey = "psych.groups.draft-retention-days";
    public const string GroupsCancelSpreadMinutesKey = "psych.groups.cancel-spread-minutes";

    /// <summary>Найбільша місткість заходу: 1…10000, типово 200.</summary>
    public async Task<int> GroupsMaxCapacity(CancellationToken ct) => Math.Clamp(await settings.Get(GroupsMaxCapacityKey, 200, ct), 1, 10000);
    public const int DraftRetentionDaysFloor = 30;

    /// <summary>Тривалість вікна опитування після проведення: 1…60 днів, типово 7.</summary>
    public async Task<int> GroupsFeedbackDays(CancellationToken ct) => Math.Clamp(await settings.Get(GroupsFeedbackDaysKey, 7, ct), 1, 60);

    /// <summary>Найдовше очікування неповного пакета голосів у черзі (ADR-0027): 1…168 годин, типово 24.</summary>
    public async Task<int> GroupsFeedbackFlushHours(CancellationToken ct) => Math.Clamp(await settings.Get(GroupsFeedbackFlushHoursKey, 24, ct), 1, 168);

    /// <summary>Поріг показу коментарів опитування: типово 8, не менше за поріг результатів (<see cref="MinGroup"/>).</summary>
    public async Task<int> GroupsFeedbackCommentsMin(CancellationToken ct) =>
        Math.Max(await MinGroup(ct), await settings.Get(GroupsFeedbackCommentsMinKey, 8, ct));

    /// <summary>За скільки годин до початку працівник ще може скасувати участь у заході (як <c>psych.booking.cancel-min-hours</c>).</summary>
    public async Task<int> GroupsCancelMinHours(CancellationToken ct) => Math.Max(0, await settings.Get(GroupsCancelMinHoursKey, 2, ct));

    /// <summary>Скільки годин учасник з листа очікування має на прийняття місця (PR 4): 1…168, типово 24.</summary>
    public async Task<int> GroupsOfferHours(CancellationToken ct) => Math.Clamp(await settings.Get(GroupsOfferHoursKey, 24, ct), 1, 168);

    /// <summary>Рознесення сповіщень про скасування заходу (хвилини): 0…120, типово 10.</summary>
    public async Task<int> GroupsCancelSpreadMinutes(CancellationToken ct) => Math.Clamp(await settings.Get(GroupsCancelSpreadMinutesKey, 10, ct), 0, 120);

    /// <summary>Строк зберігання учасників і змісту заходу після <c>ends_at</c> (нижня межа — <see cref="RetentionYearsFloor"/>).</summary>
    public async Task<int> GroupsRetentionYears(CancellationToken ct) => Math.Max(RetentionYearsFloor, await settings.Get(GroupsRetentionYearsKey, 3, ct));

    /// <summary>Скасовані заходи й непроведені чернетки (нижня межа — <see cref="DraftRetentionDaysFloor"/>).</summary>
    public async Task<int> GroupsDraftRetentionDays(CancellationToken ct) => Math.Max(DraftRetentionDaysFloor, await settings.Get(GroupsDraftRetentionDaysKey, 90, ct));

    public async Task<BookingLimits> Booking(CancellationToken ct) => new(
        Math.Max(1, await settings.Get(HorizonDays, 30, ct)),
        Math.Max(0, await settings.Get(MinLeadHours, 2, ct)),
        Math.Max(0, await settings.Get(CancelMinHours, 2, ct)),
        Math.Max(1, await settings.Get(MaxActive, 2, ct)));

    public async Task<int> DefaultSlotMinutes(CancellationToken ct) => Math.Clamp(await settings.Get(SlotDefaultMinutes, 50, ct), 10, 240);
    public async Task<int> ConsentVersion(CancellationToken ct) => Math.Max(1, await settings.Get(ConsentVersionKey, 1, ct));

    /// <summary>Версія тексту згоди кандидата на психодіагностику (Q-197).</summary>
    public async Task<int> CandidateConsentVersion(CancellationToken ct) => Math.Max(1, await settings.Get(CandidateConsentVersionKey, 1, ct));

    /// <summary>Межа черги кандидатів: 10…1000; некоректне значення — 200 з попередженням у журналі.</summary>
    public async Task<int> QueueMax(CancellationToken ct)
    {
        var value = await settings.Get(QueueMaxKey, DefaultQueueMax, ct);
        if (value is >= 10 and <= 1000) return value;
        log.LogWarning("Settings {Key}: некоректне значення {Value}, використано {Default}", QueueMaxKey, value, DefaultQueueMax);
        return DefaultQueueMax;
    }

    /// <summary>Скільки днів зберігається покинута чернетка картки кандидата (нижня межа 30).</summary>
    public async Task<int> DraftRetentionDays(CancellationToken ct) => Math.Max(DraftRetentionDaysFloor, await settings.Get(DraftRetentionDaysKey, 90, ct));
    // Жорсткі нижні межі (TDD «Зміни після рев'ю»): Settings пише роль hrm_app, тож змінити їх може будь-хто з доступом до
    // settings.setting. Послабити захист (поріг агрегатів, строки) значенням у БД не можна — лише посилити.
    public const int MinGroupFloor = 5;
    public const int RetentionYearsFloor = 3;
    public const int CancelledRetentionDaysFloor = 90;
    public const string AutoNoShowDaysKey = "psych.booking.auto-no-show-days";

    public async Task<int> MinGroup(CancellationToken ct) => Math.Max(MinGroupFloor, await settings.Get(StatsMinGroup, 5, ct));
    public async Task<int> Years(CancellationToken ct) => Math.Max(RetentionYearsFloor, await settings.Get(RetentionYears, 3, ct));
    public async Task<int> NoticeDays(CancellationToken ct) => Math.Max(1, await settings.Get(RetentionNoticeDays, 30, ct));
    public async Task<int> CancelledDays(CancellationToken ct) => Math.Max(CancelledRetentionDaysFloor, await settings.Get(CancelledRetentionDays, 90, ct));

    /// <summary>Через скільки днів після початку запис, що лишився <c>booked</c> без картки, стає «не прийшов» (і далі йде під ретенцію).</summary>
    public async Task<int> AutoNoShowDays(CancellationToken ct) => Math.Clamp(await settings.Get(AutoNoShowDaysKey, 7, ct), 1, 90);

    /// <summary>О котрій (Київ) психолог отримує нагадування про консультації дня; некоректне значення — 08:00.</summary>
    public async Task<TimeOnly> StaffDayTime(CancellationToken ct) =>
        TimeOnly.TryParseExact(await settings.Get(StaffDayTimeKey, DefaultStaffDayTime, ct), "HH:mm", out var at) ? at : new TimeOnly(8, 0);

    /// <summary>Зміщення нагадувань у хвилинах: перше — «за день» (<c>day</c>), друге — «за 2 години» (<c>2h</c>).</summary>
    public async Task<(int Day, int TwoHours)> Offsets(CancellationToken ct)
    {
        var parts = (await settings.Get(ReminderOffsets, "1440,120", ct))
            .Trim('[', ']').Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var numbers = parts.Select(p => int.TryParse(p, out var n) && n > 0 ? n : 0).Where(n => n > 0).ToList();
        return numbers.Count >= 2 ? (numbers[0], numbers[1]) : (1440, 120);
    }
}

/// <summary>
/// Готовність модуля: ключі й рядок HrmPsych задані, а матриця ролей цілісна під підключеннями цього процесу (SDR-0001, п. 1):
/// рядок <c>Hrm</c> не бачить <c>psych</c>, <c>HrmPsych</c> не бачить нічого поза <c>psych</c>. Інакше ендпоінти відповідають
/// 503 (<c>psych_unavailable</c> / <c>psych_isolation_broken</c>), джоби не працюють, решта застосунку працює.
/// </summary>
public sealed class PsychAvailability(IConfiguration configuration, ILogger<PsychAvailability> log, TimeProvider time)
{
    public const string Unavailable = "psych_unavailable";
    public const string IsolationBroken = "psych_isolation_broken";
    private static readonly TimeSpan OkTtl = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan BadTtl = TimeSpan.FromSeconds(15);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private (DateTimeOffset Until, string? Problem)? _cached;

    /// <summary>Скидає кеш результату (після зміни грантів, у тестах).</summary>
    public void Invalidate() => _cached = null;

    /// <summary>null — модуль працює; інакше код 503.</summary>
    public async Task<string?> Problem(CancellationToken ct)
    {
        if (_cached is { } c && c.Until > time.GetUtcNow()) return c.Problem;
        await _gate.WaitAsync(ct);
        try
        {
            if (_cached is { } again && again.Until > time.GetUtcNow()) return again.Problem;
            var problem = await Evaluate(ct);
            _cached = (time.GetUtcNow() + (problem is null ? OkTtl : BadTtl), problem);
            return problem;
        }
        finally { _gate.Release(); }
    }

    private async Task<string?> Evaluate(CancellationToken ct)
    {
        var psych = configuration.GetConnectionString("HrmPsych");
        var app = configuration.GetConnectionString(DbRegistration.ConnectionStringName);
        if (string.IsNullOrWhiteSpace(psych) || string.IsNullOrWhiteSpace(app))
        {
            log.LogWarning("Psychology вимкнено: не задано ConnectionStrings:HrmPsych");
            return Unavailable;
        }
        if (FieldProtectionRegistration.TryCreateDomain(configuration, "Psychology:Encryption", "psych") is { } reason)
        {
            log.LogWarning("Psychology вимкнено: ключі Psychology:Encryption некоректні ({Reason})", reason);
            return Unavailable;
        }
        try
        {
            var spec = PsychologyModule.Isolation;
            var problems = new List<string>();
            await using (var connection = new NpgsqlConnection(app))
            {
                await connection.OpenAsync(ct);
                problems.AddRange(await RoleMatrix.AppViolations(connection, await CurrentUser(connection, ct), [spec], ct));
            }
            await using (var connection = new NpgsqlConnection(psych))
            {
                await connection.OpenAsync(ct);
                problems.AddRange(await RoleMatrix.IsolatedViolations(connection, await CurrentUser(connection, ct), spec, RoleMatrix.AppRole, ct));
            }
            foreach (var problem in problems) log.LogError("Psychology: порушено ізоляцію ролей БД: {Problem}", problem);
            return problems.Count == 0 ? null : IsolationBroken;
        }
        catch (NpgsqlException ex)
        {
            log.LogError("Psychology вимкнено: підключення до БД не вдалося ({SqlState})", ex.SqlState);
            return Unavailable;
        }
    }

    private static async Task<string> CurrentUser(NpgsqlConnection connection, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("select current_user::text", connection);
        return (string)(await cmd.ExecuteScalarAsync(ct))!;
    }
}

/// <summary>Другий замок доступу (SDR-0001): дозвіл Access (перевіряє ендпоінт) і активний рядок у psych.staff. Без рядка — 404.</summary>
public sealed class PsychGate(PsychDbContext db, ICurrentUser user)
{
    private Staff? _staff;

    public async Task<Staff> RequireStaff(CancellationToken ct)
    {
        if (_staff is not null) return _staff;
        var userId = user.UserId ?? throw new NotFoundException("not_found", "Не знайдено.");
        _staff = await db.Staff.AsNoTracking().FirstOrDefaultAsync(s => s.UserId == userId && s.Active, ct)
            ?? throw new NotFoundException("not_found", "Не знайдено.");
        // Службові поля й change_log у psych отримують id психолога, не UserId (див. PsychDbContext.StaffActor).
        db.StaffActor = _staff.Id;
        return _staff;
    }

    public async Task<Staff> RequireLead(CancellationToken ct)
    {
        var staff = await RequireStaff(ct);
        return staff.IsLead ? staff : throw new NotFoundException("not_found", "Не знайдено.");
    }
}

/// <summary>
/// Журнал доступу Psychology: рядок додається в той самий DbContext, що й дія, і зберігається однією транзакцією з нею.
/// Читання без запису журналу не віддається (журнал зберігається до відповіді). Дії працівника-клієнта (<see cref="ClientKind"/>)
/// пишуться без UserId і без IP — лише HMAC <c>psych-user</c> (як <c>psych.client.user_hash</c>): відкритий id зв'язав би людину з
/// записом до психолога без ключа модуля.
/// </summary>
public sealed class PsychAccessLogger(PsychDbContext db, PsychCrypto crypto, ICurrentUser user, IHttpContextAccessor http, TimeProvider time)
{
    public const string ClientKind = "client";
    public const string SystemKind = "system";

    /// <summary>
    /// Зовнішній читач висновку кандидата — рекрутер чи керівник (порт Recruiting, PR 2): як і для психолога, пишуться <c>user_id</c> і IP.
    /// Це не клієнт служби, тож id не хешується (ADR-0024).
    /// </summary>
    public const string RecruitingKind = "recruiting";

    /// <summary>HR чи керівництво, що дивиться звіт-агрегат (<c>psych.stats.read</c>): <c>user_id</c> і IP відкриті, як у <see cref="RecruitingKind"/>.</summary>
    public const string HrKind = "hr";

    public void Add(string staffKind, string action, string entityType, IEnumerable<Guid> ids, string? reason = null)
    {
        var client = staffKind == ClientKind;
        db.AccessLog.Add(new PsychAccessLogEntry
        {
            UserId = client ? null : user.UserId,
            SubjectHash = client && user.UserId is { } id ? crypto.UserHash(id) : null,
            StaffKind = staffKind,
            Action = action,
            EntityType = entityType,
            EntityIds = ids.Distinct().ToArray(),
            Reason = reason,
            Ip = client ? null : http.HttpContext?.Connection.RemoteIpAddress?.ToString(),
            OccurredAt = time.GetUtcNow()
        });
    }

    public const string Unavailable = "access_log_unavailable";

    /// <summary>
    /// Зберігає рядок журналу з <c>await</c>. Читання даних викликає це до розшифрування (fail-closed): збій запису дає 503
    /// <c>access_log_unavailable</c>, і відповідь не містить жодного поля даних.
    /// </summary>
    public async Task Write(string staffKind, string action, string entityType, IEnumerable<Guid> ids, CancellationToken ct, string? reason = null)
    {
        Add(staffKind, action, entityType, ids, reason);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is DbUpdateException or NpgsqlException or TimeoutException)
        {
            throw new AppException(Unavailable, "Журнал доступу недоступний, тому дані не показано. Спробуйте пізніше.", StatusCodes.Status503ServiceUnavailable);
        }
    }
}

public static class PsychErrors
{
    public static bool IsUnique(Exception ex, string? constraint = null) =>
        ex is DbUpdateException { InnerException: PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } pg }
        && (constraint is null || pg.ConstraintName == constraint);

    public static NotFoundException NotFound() => new("not_found", "Не знайдено.");

    public static AppException Invalid(string message) => new("validation", message);
}
