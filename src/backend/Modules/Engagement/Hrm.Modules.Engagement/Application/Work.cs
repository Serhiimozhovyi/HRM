using Hrm.Modules.Engagement.Contracts;
using Hrm.Modules.Engagement.Domain;
using Hrm.Modules.Engagement.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Calendar;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Hrm.Modules.Engagement.Application;

// ---- План заходів ----

public sealed record PlanActionDto(
    Guid Id, Guid DepartmentId, string DepartmentName, string Title, string? Details, Guid? OwnerPersonId, string? OwnerName, DateOnly DueOn, string Status, DateOnly? DoneOn, string Light);

/// <summary>Кількості без скасованих: виконано й скільки заходів якого кольору.</summary>
public sealed record PlanSummaryDto(int Total, int Done, int Green, int Yellow, int Red);

public sealed record PlanDto(PlanSummaryDto Summary, IReadOnlyList<PlanActionDto> Items);

public sealed record SavePlanActionRequest(Guid DepartmentId, string? Title, string? Details, Guid? OwnerPersonId, DateOnly DueOn, string? Status);

internal sealed class PlanActions(EngagementDbContext db, EngagementAccess access, IEmployeeDirectory directory, IEmploymentFacts facts, TimeProvider time)
{
    private static NotFoundException NotFound() => new("plan_action_not_found", "Захід не знайдено.");

    public async Task<PlanDto> List(Guid? departmentId, CancellationToken ct)
    {
        var area = await access.AreaOf(EngagementPermissionCodes.ResultRead, ct);
        var ids = area.Under(departmentId);
        var items = await db.PlanActions.AsNoTracking().Where(a => ids.Contains(a.DepartmentId)).OrderBy(a => a.DueOn).ThenBy(a => a.Id).Take(500).ToListAsync(ct);
        var dtos = await Map(items, area, ct);
        var live = dtos.Where(a => a.Status != PlanStatuses.Cancelled).ToList();
        int Count(string light) => live.Count(a => a.Light == light);
        return new PlanDto(new PlanSummaryDto(live.Count, live.Count(a => a.Status == PlanStatuses.Done), Count(Lights.Green), Count(Lights.Yellow), Count(Lights.Red)), dtos);
    }

    private async Task<IReadOnlyList<PlanActionDto>> Map(IReadOnlyList<PlanAction> items, Area area, CancellationToken ct)
    {
        var today = Kyiv.Today(time);
        var owners = items.Where(a => a.OwnerPersonId is not null).Select(a => a.OwnerPersonId!.Value).Distinct().ToList();
        var names = (await directory.GetCards(owners, ct)).ToDictionary(c => c.PersonId, c => c.FullName);
        return items.Select(a => new PlanActionDto(a.Id, a.DepartmentId, area.Name(a.DepartmentId), a.Title, a.Details, a.OwnerPersonId,
            a.OwnerPersonId is { } o ? names.GetValueOrDefault(o) : null, a.DueOn, a.Status, a.DoneOn, a.Light(today))).ToList();
    }

    public async Task<PlanActionDto> Save(Guid? id, SavePlanActionRequest r, CancellationToken ct)
    {
        var area = await access.AreaOf(EngagementPermissionCodes.PlanManage, ct);
        if (!area.Has(r.DepartmentId)) throw EngagementAccess.DepartmentNotFound();
        PlanAction a;
        if (id is { } existing)
        {
            a = await db.PlanActions.FirstOrDefaultAsync(x => x.Id == existing, ct) ?? throw NotFound();
            if (!area.Has(a.DepartmentId)) throw NotFound();
            if (a.DepartmentId != r.DepartmentId) throw Input.Invalid("Підрозділ заходу не змінюється. Створіть новий захід.");
        }
        else db.PlanActions.Add(a = new PlanAction(r.DepartmentId));
        var status = r.Status ?? PlanStatuses.Planned;
        if (!PlanStatuses.All.Contains(status)) throw Input.Invalid("Невідомий стан заходу.");
        var today = Kyiv.Today(time);
        if (r.DueOn < new DateOnly(2020, 1, 1) || r.DueOn > today.AddYears(5)) throw Input.Invalid("Перевірте строк заходу.");
        if (r.OwnerPersonId is { } owner && owner != a.OwnerPersonId)
        {
            var place = (await facts.GetMainPlacements([owner], today, ct)).FirstOrDefault();
            if (place is not { Active: true, DepartmentId: { } d } || !area.Has(d)) throw Input.Invalid("Відповідальний має працювати у ваших підрозділах.");
        }
        a.Update(Input.Text(r.Title, PlanAction.TitleMax, "Захід"), Input.Optional(r.Details, PlanAction.DetailsMax, "Подробиці"), r.OwnerPersonId, r.DueOn, status, today);
        await db.SaveChangesAsync(ct);
        return (await Map([a], area, ct))[0];
    }

    public async Task Delete(Guid id, CancellationToken ct)
    {
        var area = await access.AreaOf(EngagementPermissionCodes.PlanManage, ct);
        var a = await db.PlanActions.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null || !area.Has(a.DepartmentId)) throw NotFound();
        db.PlanActions.Remove(a);
        await db.SaveChangesAsync(ct);
    }
}

// ---- КРІ ----

/// <summary><c>percent</c> null — факту ще немає.</summary>
public sealed record KpiGoalDto(
    Guid Id, string Title, string Unit, string Direction, int Weight, decimal Target, decimal? Actual, DateOnly? ActualOn, string? Note, decimal? Percent, string Light);

/// <summary>Посада підрозділу з показниками. <c>editable</c> false — це ваша власна посада, її показники веде хтось інший.</summary>
public sealed record KpiPositionDto(
    Guid DepartmentId, string DepartmentName, Guid PositionId, string PositionName, decimal? Percent, string Light, int Weight, int WithActual, bool Editable, IReadOnlyList<KpiGoalDto> Goals);

public sealed record KpiYearDto(int Year, int YellowFrom, IReadOnlyList<KpiPositionDto> Positions);

public sealed record CreateKpiRequest(int Year, Guid DepartmentId, Guid PositionId, string? Title, string? Unit, string? Direction, int Weight, decimal Target);
public sealed record UpdateKpiRequest(string? Title, string? Unit, string? Direction, int Weight, decimal Target);
public sealed record SetKpiActualRequest(decimal? Actual, string? Note);
public sealed record EngagementPositionDto(Guid Id, string Name);

internal sealed class KpiGoals(EngagementDbContext db, EngagementAccess access, IOrgOverview overview, IEmploymentFacts facts, ISettings settings, TimeProvider time)
{
    private static NotFoundException NotFound() => new("kpi_not_found", "Показник не знайдено.");

    private const string Manage = EngagementPermissionCodes.KpiManage;

    /// <summary>Посади (з підрозділом), які обіймає сам користувач.</summary>
    private async Task<HashSet<(Guid, Guid)>> Own(CancellationToken ct)
    {
        var selves = await access.Selves(ct);
        return selves.Count == 0 ? [] : (await facts.GetHeldPositions(selves, Kyiv.Today(time), false, ct)).Select(h => (h.DepartmentId, h.PositionId)).ToHashSet();
    }

    public async Task<KpiYearDto> List(int year, Guid? departmentId, CancellationToken ct)
    {
        CheckYear(year);
        var area = await access.AreaOf(Manage, ct);
        var ids = area.Under(departmentId);
        var goals = await db.KpiGoals.AsNoTracking().Where(k => k.Year == year && ids.Contains(k.DepartmentId)).OrderByDescending(k => k.Weight).ThenBy(k => k.Id).ToListAsync(ct);
        var yellow = await YellowFrom(ct);
        var positions = await facts.GetPositionNames(goals.Select(g => g.PositionId).Distinct().ToList(), ct);
        var own = await Own(ct);
        var order = area.Tree.Select((d, i) => (d.Id, i)).ToDictionary(x => x.Id, x => x.i);
        return new KpiYearDto(year, yellow, goals.GroupBy(g => (g.DepartmentId, g.PositionId)).Select(g =>
        {
            var items = g.Select(k => Map(k, yellow)).ToList();
            var total = KpiRules.Total(items.Select(i => (i.Weight, i.Percent)));
            return new KpiPositionDto(g.Key.DepartmentId, area.Name(g.Key.DepartmentId), g.Key.PositionId, positions.GetValueOrDefault(g.Key.PositionId) ?? "—", total, KpiRules.Light(total, yellow),
                items.Sum(i => i.Weight), items.Count(i => i.Percent is not null), !own.Contains(g.Key), items);
        }).OrderBy(p => order.GetValueOrDefault(p.DepartmentId)).ThenBy(p => p.PositionName, StringComparer.CurrentCulture).ToList());
    }

    private Task<int> YellowFrom(CancellationToken ct) => settings.Get(EngagementSettings.KpiYellowFrom, EngagementSettings.DefaultKpiYellowFrom, ct);

    private static KpiGoalDto Map(KpiGoal k, int yellow)
    {
        var percent = KpiRules.Percent(k.Direction, k.Target, k.Actual);
        return new KpiGoalDto(k.Id, k.Title, k.Unit, k.Direction, k.Weight, k.Target, k.Actual, k.ActualOn, k.Note, percent, KpiRules.Light(percent, yellow));
    }

    /// <summary>Посади штатного розкладу підрозділу (без дочірніх) для форми.</summary>
    public async Task<IReadOnlyList<EngagementPositionDto>> Positions(Guid departmentId, CancellationToken ct)
    {
        if (!(await access.AreaOf(Manage, ct)).Has(departmentId)) throw EngagementAccess.DepartmentNotFound();
        return (await overview.GetStaffing([departmentId], Kyiv.Today(time), ct)).Select(r => new EngagementPositionDto(r.PositionId, r.PositionName)).DistinctBy(p => p.Id)
            .OrderBy(p => p.Name, StringComparer.CurrentCulture).ToList();
    }

    private void CheckYear(int year)
    {
        var now = Kyiv.Today(time).Year;
        if (year < 2020 || year > now + 1) throw Input.Invalid($"Рік — від 2020 до {now + 1}.");
    }

    /// <summary>Показники однієї посади змінюються по черзі: інакше дві одночасні зміни разом перевищили б 100 % ваги.</summary>
    private async Task<IDbContextTransaction> Lock(KpiGoal k, CancellationToken ct)
    {
        var tx = await db.Database.BeginTransactionAsync(ct);
        var key = $"engage.kpi:{k.Year}:{k.DepartmentId}:{k.PositionId}";
        await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
        return tx;
    }

    private async Task Fill(KpiGoal k, string? title, string? unit, string? direction, int weight, decimal target, CancellationToken ct)
    {
        if (weight is < 1 or > 100) throw Input.Invalid("Вага — від 1 до 100 %.");
        if (target <= 0 || target > 1_000_000_000_000m) throw Input.Invalid("Ціль має бути більшою за нуль.");
        if (direction is not (KpiDirections.Up or KpiDirections.Down)) throw Input.Invalid("Оберіть, що краще: більше чи менше.");
        var others = await db.KpiGoals.Where(x => x.Year == k.Year && x.DepartmentId == k.DepartmentId && x.PositionId == k.PositionId && x.Id != k.Id).SumAsync(x => x.Weight, ct);
        if (others + weight > 100) throw new AppException("kpi_weight", $"Сума ваг показників посади — не більше 100 %. Вільно {100 - others} %.");
        k.Update(Input.Text(title, KpiGoal.TitleMax, "Показник"), Input.Text(unit, KpiGoal.UnitMax, "Одиниця"), direction, weight, Math.Round(target, 2));
    }

    private async Task<KpiGoalDto> Save(KpiGoal k, CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new AppException("kpi_conflict", "Показник щойно змінив хтось інший. Оновіть сторінку.", 409); }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            throw new AppException("kpi_exists", "Такий показник для цієї посади вже є.", 409);
        }
        return Map(k, await YellowFrom(ct));
    }

    private async Task EnsureNotOwn(Guid departmentId, Guid positionId, CancellationToken ct)
    {
        if ((await Own(ct)).Contains((departmentId, positionId))) throw new AppException("kpi_own_position", "Показники власної посади веде ваш керівник або HR.", 403);
    }

    public async Task<KpiGoalDto> Create(CreateKpiRequest r, CancellationToken ct)
    {
        CheckYear(r.Year);
        if ((await Positions(r.DepartmentId, ct)).All(p => p.Id != r.PositionId)) throw Input.Invalid("Такої посади немає у штатному розкладі підрозділу.");
        await EnsureNotOwn(r.DepartmentId, r.PositionId, ct);
        var k = new KpiGoal(r.Year, r.DepartmentId, r.PositionId);
        await using var tx = await Lock(k, ct);
        await Fill(k, r.Title, r.Unit, r.Direction, r.Weight, r.Target, ct);
        db.KpiGoals.Add(k);
        var saved = await Save(k, ct);
        await tx.CommitAsync(ct);
        return saved;
    }

    private async Task<KpiGoal> Load(Guid id, CancellationToken ct)
    {
        var k = await db.KpiGoals.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (k is null || !(await access.Scope(Manage, ct)).Allows(k.DepartmentId)) throw NotFound();
        await EnsureNotOwn(k.DepartmentId, k.PositionId, ct);
        return k;
    }

    public async Task<KpiGoalDto> Update(Guid id, UpdateKpiRequest r, CancellationToken ct)
    {
        var k = await Load(id, ct);
        await using var tx = await Lock(k, ct);
        await Fill(k, r.Title, r.Unit, r.Direction, r.Weight, r.Target, ct);
        var saved = await Save(k, ct);
        await tx.CommitAsync(ct);
        return saved;
    }

    public async Task<KpiGoalDto> SetActual(Guid id, SetKpiActualRequest r, CancellationToken ct)
    {
        var k = await Load(id, ct);
        if (r.Actual is < 0 or > 1_000_000_000_000m) throw Input.Invalid("Факт не може бути від'ємним.");
        k.SetActual(r.Actual is { } a ? Math.Round(a, 2) : null, Input.Optional(r.Note, KpiGoal.NoteMax, "Примітка"), Kyiv.Today(time));
        return await Save(k, ct);
    }

    public async Task Delete(Guid id, CancellationToken ct)
    {
        db.KpiGoals.Remove(await Load(id, ct));
        await db.SaveChangesAsync(ct);
    }
}

// ---- Календар ----

public sealed record AgendaItemDto(
    Guid Id, string Kind, [property: Sensitive] string Title, DateTimeOffset StartsAt, DateTimeOffset? EndsAt, [property: Sensitive] string? Place, [property: Sensitive] string Notes, bool Done,
    int? RemindMinutes);

public sealed record SaveAgendaItemRequest(
    string? Kind, [property: Sensitive] string? Title, DateTimeOffset StartsAt, DateTimeOffset? EndsAt, [property: Sensitive] string? Place, [property: Sensitive] string? Notes, int? RemindMinutes);

public sealed record SetAgendaDoneRequest(bool Done);

/// <summary>Особистий календар: лише власні записи; чужий не відрізняється від неіснуючого.</summary>
internal sealed class Agenda(EngagementDbContext db, EngagementAccess access, EngagementCrypto crypto, TimeProvider time)
{
    public const int MaxDays = 62;

    private async Task<AgendaItem> Load(Guid id, CancellationToken ct)
    {
        var me = access.UserId;
        return await db.Agenda.FirstOrDefaultAsync(a => a.Id == id && a.UserId == me, ct) ?? throw new NotFoundException("agenda_not_found", "Подію не знайдено.");
    }

    private AgendaItemDto Map(AgendaItem a) =>
        new(a.Id, a.Kind, a.Title, a.StartsAt, a.EndsAt, a.Place, crypto.ReadNotes(a.Id, a.Notes), a.DoneAt is not null, a.RemindMinutes);

    public async Task<IReadOnlyList<AgendaItemDto>> List(DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        if (to <= from || (to - from).TotalDays > MaxDays) throw Input.Invalid($"Період — від одного до {MaxDays} днів.");
        var (me, start, end) = (access.UserId, from.ToUniversalTime(), to.ToUniversalTime());
        // Зустріч, що почалася раніше й ще триває, теж належить періоду.
        var rows = await db.Agenda.AsNoTracking().Where(a => a.UserId == me && a.StartsAt < end && (a.StartsAt >= start || a.EndsAt > start)).OrderBy(a => a.StartsAt).ThenBy(a => a.Id)
            .Take(1000).ToListAsync(ct);
        return rows.Select(Map).ToList();
    }

    public async Task<AgendaItemDto> Save(Guid? id, SaveAgendaItemRequest r, CancellationToken ct)
    {
        if (r.Kind is not (AgendaKinds.Meeting or AgendaKinds.Task)) throw Input.Invalid("Оберіть зустріч або задачу.");
        var (starts, ends) = (r.StartsAt.ToUniversalTime(), r.Kind == AgendaKinds.Meeting ? r.EndsAt?.ToUniversalTime() : null);
        if (r.Kind == AgendaKinds.Meeting && (ends is not { } e || e <= starts || (e - starts).TotalHours > 24)) throw Input.Invalid("Кінець зустрічі має бути пізніше за початок і не далі ніж за добу.");
        if (Math.Abs((starts - time.GetUtcNow()).TotalDays) > 730) throw Input.Invalid("Дата має бути в межах двох років.");
        if (r.RemindMinutes is < 0 or > 10080) throw Input.Invalid("Нагадати можна не раніше ніж за тиждень.");
        var title = Input.Text(r.Title, AgendaItem.TitleMax, "Назва");
        var place = Input.Optional(r.Place, AgendaItem.PlaceMax, "Місце");
        var notes = Input.Optional(r.Notes, AgendaItem.NotesMax, "Нотатки");
        AgendaItem a;
        if (id is { } existing) a = await Load(existing, ct);
        else db.Agenda.Add(a = new AgendaItem(access.UserId));
        a.Update(r.Kind, title, starts, ends, place, crypto.ProtectNotes(a.Id, notes), r.RemindMinutes, time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return Map(a);
    }

    public async Task<AgendaItemDto> SetDone(Guid id, bool done, CancellationToken ct)
    {
        var a = await Load(id, ct);
        a.SetDone(done, time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return Map(a);
    }

    public async Task Delete(Guid id, CancellationToken ct)
    {
        db.Agenda.Remove(await Load(id, ct));
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Файл для Outlook чи іншого календаря. Нотаток у ньому немає: вони лишаються в HRM.</summary>
    public async Task<string> File(Guid id, CancellationToken ct)
    {
        var a = await Load(id, ct);
        return CalendarFile.Build(new CalendarEntry($"agenda-{a.Id}", a.StartsAt, a.EndsAt ?? a.StartsAt.AddMinutes(30), a.Title, Location: a.Place, Private: true), "Agenda", time.GetUtcNow());
    }
}
