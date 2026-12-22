using Hrm.Modules.Access.Contracts;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Domain;
using Hrm.Modules.HrAdmin.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.HrAdmin.Application;

/// <summary>
/// Задачі ІТ «змінити доступи» після наказу про переведення (БВ-2). Окремого дозволу немає: беремо наявний <c>access.assignment.write</c> (видає доступи в
/// HRM; його мають ІТ-адміністратор і HR-адміністратор) з його областю за підрозділом події (Q-364). Чужа задача — 404.
/// </summary>
internal sealed class AccessChanges(
    HrAdminDbContext db, IDataScope scope, ICurrentUser user, IEmployeeDirectory people, IEmploymentFacts facts, IAccessDirectory directory, TimeProvider time)
{
    /// <summary>Дозвіл належить Access; HR Admin знає лише його код (у Contracts Access кодів дозволів немає).</summary>
    public const string Permission = "access.assignment.write";

    public static NotFoundException NotFound() => new("access_change_not_found", "Задачу на зміну доступів не знайдено.");

    /// <summary>Події із задачею в області дозволу; переведення самого користувача він не бачить (як і решту подій про себе).</summary>
    public async Task<IQueryable<HrEvent>> Visible(CancellationToken ct)
    {
        var q = db.HrEvents.Where(e => e.AccessStatus != null);
        if (user.EmployeeId is { } self) q = q.Where(e => e.PersonId != self);
        var s = user.Has(Permission) ? await scope.DepartmentIds(Permission, ct) : DepartmentScope.None;
        if (s.Unrestricted) return q;
        var ids = s.DepartmentIds.ToList();
        return q.Where(e => ids.Contains(e.DepartmentId) || (e.TargetDepartmentId != null && ids.Contains(e.TargetDepartmentId.Value)));
    }

    public async Task<AccessChangePage> List(string? status, string? cursor, int limit, CancellationToken ct)
    {
        status = string.IsNullOrWhiteSpace(status) ? HrEventAccessStates.Open : status;
        if (status is not (HrEventAccessStates.Open or HrEventAccessStates.Done)) throw new AppException("validation", "Стан має бути open або done.", 422);
        limit = Math.Clamp(limit, 1, 100);
        var q = (await Visible(ct)).AsNoTracking().Where(e => e.AccessStatus == status);
        // Відкриті — від найближчого строку; виконані — від найновіших подій (номер зростає).
        var done = status == HrEventAccessStates.Done;
        if (done)
        {
            if (long.TryParse(cursor, out var before)) q = q.Where(e => e.Number < before);
            q = q.OrderByDescending(e => e.Number);
        }
        else
        {
            if (Cursor.Parse(cursor) is { } c) q = q.Where(e => e.AccessDueOn > c.Date || (e.AccessDueOn == c.Date && e.Id.CompareTo(c.Id) > 0));
            q = q.OrderBy(e => e.AccessDueOn).ThenBy(e => e.Id);
        }
        var rows = await q.Take(limit + 1).Select(e => new Row(e, EF.Property<uint>(e, "xmin"))).ToListAsync(ct);
        var page = rows.Take(limit).ToList();
        var next = rows.Count <= limit ? null : done
            ? page[^1].Event.Number.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : Cursor.Format(page[^1].Event.AccessDueOn!.Value, page[^1].Event.Id);
        return new AccessChangePage(await Items(page, ct), next);
    }

    public async Task<AccessChangeItemDto> Done(Guid id, uint? version, CancellationToken ct)
    {
        var e = await (await Visible(ct)).FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw NotFound();
        if (version is not { } v) throw new AppException("validation", "Вкажіть версію (version).", 422);
        db.Entry(e).Property<uint>("xmin").OriginalValue = v;
        e.CompleteAccessChange(user.UserId ?? throw new ForbiddenException(), time.GetUtcNow());
        db.Touch(e);
        db.TrackNewLog(e);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new AppException("version_conflict", "Подію вже змінено: оновіть сторінку.", 409); }
        return (await Items([new Row(e, db.Entry(e).Property<uint>("xmin").CurrentValue)], ct))[0];
    }

    private sealed record Row(HrEvent Event, uint Version);

    private async Task<IReadOnlyList<AccessChangeItemDto>> Items(IReadOnlyList<Row> rows, CancellationToken ct)
    {
        var today = Kyiv.Today(time);
        var events = rows.Select(r => r.Event).ToList();
        var names = (await people.GetCards(events.Where(e => e.PersonId != null).Select(e => e.PersonId!.Value).Distinct().ToList(), ct)).ToDictionary(c => c.PersonId, c => c.FullName);
        var departments = await facts.GetDepartmentNames(events.SelectMany(e => new[] { e.DepartmentId, e.TargetDepartmentId ?? e.DepartmentId }).Distinct().ToList(), ct);
        var positions = await facts.GetPositionNames(events.Where(e => e.TargetPositionId != null).Select(e => e.TargetPositionId!.Value).Distinct().ToList(), ct);
        var users = (await directory.GetUsers(events.Where(e => e.AccessDoneBy != null).Select(e => e.AccessDoneBy!.Value).Distinct().ToList(), ct)).ToDictionary(u => u.UserId, u => u.Name);
        return rows.Select(r =>
        {
            var e = r.Event;
            return new AccessChangeItemDto(e.Id, HrEventNumber.Format(e.Number), e.PersonId is { } p ? names.GetValueOrDefault(p) : null,
                departments.GetValueOrDefault(e.DepartmentId), e.TargetDepartmentId is { } td ? departments.GetValueOrDefault(td) : null,
                e.TargetPositionId is { } tp ? positions.GetValueOrDefault(tp) : null, e.EffectiveDate, e.TemporaryUntil, e.AccessStatus!, e.AccessDueOn,
                e.AccessStatus == HrEventAccessStates.Open && e.AccessDueOn < today, e.AccessDoneAt, e.AccessDoneBy is { } by ? users.GetValueOrDefault(by) : null, r.Version);
        }).ToList();
    }
}
