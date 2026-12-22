using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Domain;
using Hrm.Modules.HrAdmin.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.HrAdmin.Application;

/// <summary>Коди видів задач і ключів: один перелік для імпорту, джоб і екранів.</summary>
public static class ControlTaskKinds
{
    public const string DeadlinePrefix = "deadline.";
    public const string Reservation = "military.reservation";
    public const string Deferral = "military.deferral";
    public const string MilitaryMobilized = "military.mobilized";
    public const string MilitaryDemobilized = "military.demobilized";
    public const string MilitaryReservationRemoved = "military.reservation-removed";
    public const string MilitaryNewHire = "military.new-hire";
    public const string MilitaryDismissed = "military.dismissed";

    public static readonly IReadOnlyList<string> MilitaryEvents =
        [MilitaryMobilized, MilitaryDemobilized, MilitaryReservationRemoved, MilitaryNewHire, MilitaryDismissed];

    public static string Deadline(string kind) => DeadlinePrefix + kind;

    public static string Name(string kind) => kind switch
    {
        MilitaryMobilized => "Облікова подія: перевірити відсутність і збереження місця",
        MilitaryDemobilized => "Облікова подія: оформити повернення",
        MilitaryReservationRemoved => "Облікова подія: перевірити підставу",
        MilitaryNewHire => "Новий працівник: перевірити облік",
        MilitaryDismissed => "Звільнення: перевірити облік",
        Reservation => "Строк бронювання",
        Deferral => "Строк відстрочки",
        _ when kind.StartsWith(DeadlinePrefix, StringComparison.Ordinal) => DeadlineKinds.Name(kind[DeadlinePrefix.Length..]),
        _ when DataRules.RuleOf(kind) is { } rule => DataRules.Find(rule)?.Name ?? kind,
        _ => kind
    };

    /// <summary>Нейтральна назва для вхідних і повідомлень військового обліку: без статусу, ПІБ і реквізитів.</summary>
    public static string NeutralMilitaryName(string kind) => kind == Reservation ? "Строк бронювання" : "Облікова подія";
}

/// <summary>Створення задач: одна жива задача на (вид, ключ) — повторний виклик не дублює (частковий унікальний індекс страхує паралельні запуски).</summary>
internal static class ControlTaskFactory
{
    public static async Task<ControlTask?> EnsureLive(
        HrAdminDbContext db, string area, string kind, string subjectKey, string permission, Guid? departmentId, Guid? personId, Guid? employmentId,
        Guid? recordId, DateOnly today, DateTimeOffset now, Guid? deadlineId = null, DateOnly? dueOn = null, string? stage = null, bool raiseMilitary = false, bool onlyOnce = false,
        CancellationToken ct = default)
    {
        var existing = db.ChangeTracker.Entries<ControlTask>().Any(e => e.Entity.Kind == kind && e.Entity.SubjectKey == subjectKey && (e.Entity.IsLive || onlyOnce));
        if (existing) return null;
        var query = db.ControlTasks.AsNoTracking().Where(t => t.Kind == kind && t.SubjectKey == subjectKey);
        if (!onlyOnce) query = query.Where(t => t.Status == ControlTaskStatuses.Open || t.Status == ControlTaskStatuses.Dismissed);
        if (await query.AnyAsync(ct)) return null;
        var task = new ControlTask(area, kind, subjectKey, permission, departmentId, personId, employmentId, recordId, deadlineId, dueOn, today, stage);
        db.ControlTasks.Add(task);
        db.ControlTaskEvents.Add(new ControlTaskEvent(task.Id, now, ControlEventKinds.Opened, null));
        if (raiseMilitary) task.RaiseMilitaryEvent();
        return task;
    }
}
