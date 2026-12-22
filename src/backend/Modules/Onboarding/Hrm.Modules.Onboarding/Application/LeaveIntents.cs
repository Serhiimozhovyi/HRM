using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Onboarding.Domain;
using Hrm.Modules.Onboarding.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Onboarding.Application;

/// <summary>
/// Моє звернення. <c>recipients</c> — імена тих, хто його побачить; порожньо — надіслати зараз нікому. <c>current</c> null — відкритого звернення немає.
/// </summary>
public sealed record MyLeaveIntentDto(IReadOnlyList<string> Recipients, MyLeaveIntentItemDto? Current);
public sealed record MyLeaveIntentItemDto(Guid Id, string Status, DateTimeOffset SubmittedAt, [property: Sensitive] DateOnly? PlannedOn, [property: Sensitive] string Message);

public sealed record SubmitLeaveIntentRequest([property: Sensitive] string? Message, [property: Sensitive] DateOnly? PlannedOn);

public sealed record LeaveIntentRowDto(
    Guid Id, string FullName, string? PositionName, string? DepartmentName, string Status, DateTimeOffset SubmittedAt, [property: Sensitive] DateOnly? PlannedOn, string? TakenByName,
    string? Outcome, DateTimeOffset? ClosedAt);

public sealed record LeaveIntentDto(LeaveIntentRowDto Intent, [property: Sensitive] string Message, [property: Sensitive] string? Note);

public sealed record CloseLeaveIntentRequest(string? Outcome, [property: Sensitive] string? Note);

/// <summary>
/// Намір звільнитися (ADR-0041). Читають лише власники <c>offboarding.intent.read</c>, чия область покриває підрозділ працівника (HRBP), і ніколи сам автор чи його керівник (безпосередній або голова підрозділу), навіть із роллю HRBP.
/// Керівник і кадровик не дізнаються: для них звернення не існує. Кожен перегляд — у журнал доступу до того, як дані віддано.
/// </summary>
internal sealed class LeaveIntents(
    OnboardingDbContext db, ICurrentUser user, IDataScope scope, IAccessDirectory accounts, IEmployeeDirectory directory, IEmploymentFacts facts, IFieldProtector protector,
    IAccessLog log, TimeProvider time) : ILeaveIntentAudience
{
    private const string EntityType = "LeaveIntent";

    private static NotFoundException NotFound() => new("leave_intent_not_found", "Звернення не знайдено.");
    private static AppException Invalid(string message) => new("validation", message);
    private Guid Me => user.UserId ?? throw new ForbiddenException();

    private string Protect(Guid id, string field, string? text) => string.IsNullOrWhiteSpace(text) ? "" : protector.Protect(text.Trim(), $"onboard.leave_intent:{id}:{field}");
    private string Read(Guid id, string field, string body) => body.Length == 0 ? "" : protector.Unprotect(body, $"onboard.leave_intent:{id}:{field}");

    // ---- Працівник ----

    private async Task<IReadOnlyList<Guid>> Selves(CancellationToken ct) => user.EmployeeId is { } me ? [me]
        : user.VerifiedEmail is { } email ? (await directory.FindPersonsByEmail([email.Trim().ToLowerInvariant()], ct)).Select(p => p.PersonId).Distinct().ToList() : [];

    /// <summary>Особа, підрозділ і керівники автора; null — обліковий запис не зв'язано з чинним місцем роботи.</summary>
    private async Task<(Guid Person, Guid Department, IReadOnlyList<Guid> Managers)?> MyPlace(CancellationToken ct)
    {
        var selves = await Selves(ct);
        // Один email на двох осіб — не вгадуємо, від чийого імені звернення.
        if (selves.Count != 1) return null;
        return (await facts.GetMainPlacements(selves, Kyiv.Today(time), ct)).FirstOrDefault() is { Active: true, DepartmentId: { } department } p
            ? (p.PersonId, department, new[] { p.ManagerPersonId, p.DepartmentHeadPersonId }.OfType<Guid>().Where(m => m != p.PersonId).ToList()) : null;
    }

    private async Task<IReadOnlyList<UserRef>> Readers(Guid departmentId, Guid authorUserId, IReadOnlyCollection<Guid> hiddenFrom, CancellationToken ct)
    {
        var users = (await accounts.FindUsersByPermission(OffboardingPermissions.IntentRead, departmentId, ct)).Where(u => u.UserId != authorUserId).ToList();
        if (hiddenFrom.Count == 0 || users.Count == 0) return users;
        // Обліковий запис керівника впізнаємо за прив'язкою до особи або, як і при вході, за email.
        var linked = await accounts.GetEmployeeIds(users.Select(u => u.UserId).ToList(), ct);
        static string Key(string? email) => email?.Trim().ToLowerInvariant() ?? "";
        var emails = (await directory.FindPersonsByEmail(users.Select(u => Key(u.Email)).Where(e => e.Length > 0).Distinct().ToList(), ct))
            .Where(p => hiddenFrom.Contains(p.PersonId)).Select(p => Key(p.Email)).ToHashSet();
        return users.Where(u => linked.TryGetValue(u.UserId, out var person) ? !hiddenFrom.Contains(person) : !emails.Contains(Key(u.Email))).ToList();
    }

    private IQueryable<LeaveIntent> MyOpen() =>
        db.LeaveIntents.Where(i => i.UserId == Me && (i.Status == LeaveIntentStatuses.New || i.Status == LeaveIntentStatuses.InWork));

    public async Task<MyLeaveIntentDto> Mine(CancellationToken ct)
    {
        var current = await MyOpen().AsNoTracking().FirstOrDefaultAsync(ct);
        (Guid Department, IReadOnlyList<Guid> Hidden)? place = current is not null ? (current.DepartmentId, current.HiddenFrom)
            : await MyPlace(ct) is { } my ? (my.Department, my.Managers) : null;
        var names = place is { } d ? (await Readers(d.Department, Me, d.Hidden, ct)).Select(u => u.Name).Order(StringComparer.CurrentCulture).ToList() : [];
        return new MyLeaveIntentDto(names, current is null ? null
            : new MyLeaveIntentItemDto(current.Id, current.Status, current.SubmittedAt, current.PlannedOn, Read(current.Id, "message", current.Message)));
    }

    public async Task<MyLeaveIntentDto> Submit(SubmitLeaveIntentRequest r, CancellationToken ct)
    {
        var message = r.Message?.Trim();
        if (message?.Length > LeaveIntent.MessageMax) throw Invalid($"Повідомлення — до {LeaveIntent.MessageMax} символів.");
        var today = Kyiv.Today(time);
        if (r.PlannedOn is { } on && (on < today || on > today.AddYears(1))) throw Invalid("Орієнтовна дата — від сьогодні й не далі ніж за рік.");
        var place = await MyPlace(ct);
        if (place is not { } p || (await Readers(p.Department, Me, p.Managers, ct)).Count == 0)
            throw new AppException("leave_intent_no_recipient", "За вашим підрозділом не закріплено HR-партнера. Зверніться до HR особисто.", 409);
        if (await MyOpen().AnyAsync(ct)) throw Exists();
        var intent = new LeaveIntent(p.Person, Me, p.Department, p.Managers, r.PlannedOn, time.GetUtcNow());
        intent.SetMessage(Protect(intent.Id, "message", message));
        db.LeaveIntents.Add(intent);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" }) { throw Exists(); }
        return await Mine(ct);
    }

    private static AppException Exists() => new("leave_intent_exists", "Ви вже надіслали звернення. Його можна відкликати.", 409);

    public async Task Withdraw(CancellationToken ct)
    {
        var intent = await MyOpen().FirstOrDefaultAsync(ct) ?? throw NotFound();
        intent.Withdraw(time.GetUtcNow());
        await db.SaveChangesAsync(ct);
    }

    // ---- HRBP ----

    /// <summary>Єдине правило видимості: сторінка звернень і «Вхідні» беруть його звідси.</summary>
    public async Task<IQueryable<LeaveIntent>> Visible(CancellationToken ct)
    {
        var allowed = await scope.DepartmentIds(OffboardingPermissions.IntentRead, ct);
        var (me, ids, all, selves) = (Me, allowed.DepartmentIds.ToList(), allowed.Unrestricted, (await Selves(ct)).ToList());
        return db.LeaveIntents.Where(i => i.UserId != me && !i.HiddenFrom.Any(p => selves.Contains(p)) && i.Status != LeaveIntentStatuses.Withdrawn && (all || ids.Contains(i.DepartmentId)));
    }

    public async Task<IReadOnlyList<LeaveIntentRowDto>> List(bool closed, CancellationToken ct)
    {
        var rows = await (await Visible(ct)).AsNoTracking().Where(i => (i.Status == LeaveIntentStatuses.Closed) == closed).OrderByDescending(i => i.SubmittedAt).Take(200).ToListAsync(ct);
        if (rows.Count > 0) await log.RecordMany(EntityType, rows.Select(r => r.Id).ToList(), AccessActions.List, ct);
        return await Map(rows, ct);
    }

    private async Task<IReadOnlyList<LeaveIntentRowDto>> Map(IReadOnlyList<LeaveIntent> rows, CancellationToken ct)
    {
        var cards = (await directory.GetCards(rows.Select(r => r.PersonId).Distinct().ToList(), ct)).ToDictionary(c => c.PersonId);
        var takers = (await accounts.GetUsers(rows.Where(r => r.TakenBy is not null).Select(r => r.TakenBy!.Value).Distinct().ToList(), ct)).ToDictionary(u => u.UserId, u => u.Name);
        return rows.Select(r => cards.GetValueOrDefault(r.PersonId) is var card ? new LeaveIntentRowDto(r.Id, card?.FullName ?? "—", card?.PositionName, card?.DepartmentName, r.Status, r.SubmittedAt,
            r.PlannedOn, r.TakenBy is { } t ? takers.GetValueOrDefault(t) : null, r.Outcome, r.ClosedAt) : null!).ToList();
    }

    private async Task<LeaveIntent> Load(Guid id, CancellationToken ct) => await (await Visible(ct)).FirstOrDefaultAsync(i => i.Id == id, ct) ?? throw NotFound();

    private async Task<LeaveIntentDto> Card(LeaveIntent i, CancellationToken ct) =>
        new((await Map([i], ct))[0], Read(i.Id, "message", i.Message), i.Note.Length == 0 ? null : Read(i.Id, "note", i.Note));

    public async Task<LeaveIntentDto> Get(Guid id, CancellationToken ct)
    {
        var intent = await Load(id, ct);
        await log.Record(EntityType, id, AccessActions.View, ct);
        return await Card(intent, ct);
    }

    private async Task<LeaveIntentDto> Change(Guid id, Action<LeaveIntent> change, CancellationToken ct)
    {
        var intent = await Load(id, ct);
        await log.Record(EntityType, id, AccessActions.View, ct);
        change(intent);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new AppException("leave_intent_conflict", "Звернення щойно змінилося. Оновіть сторінку.", 409); }
        return await Card(intent, ct);
    }

    public Task<LeaveIntentDto> Take(Guid id, CancellationToken ct) => Change(id, i => i.Take(Me), ct);

    public Task<LeaveIntentDto> Close(Guid id, CloseLeaveIntentRequest r, CancellationToken ct)
    {
        if (r.Outcome is null || !LeaveIntentOutcomes.All.Contains(r.Outcome)) throw Invalid("Оберіть підсумок розмови.");
        if (r.Note?.Trim().Length > LeaveIntent.NoteMax) throw Invalid($"Нотатка — до {LeaveIntent.NoteMax} символів.");
        return Change(id, i => i.Close(Me, r.Outcome, Protect(i.Id, "note", r.Note), time.GetUtcNow()), ct);
    }

    async Task<IReadOnlyList<Guid>> ILeaveIntentAudience.Readers(Guid intentId, CancellationToken ct)
    {
        var i = await db.LeaveIntents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == intentId && x.Status == LeaveIntentStatuses.New, ct);
        return i is null ? [] : (await Readers(i.DepartmentId, i.UserId, i.HiddenFrom, ct)).Select(u => u.UserId).ToList();
    }
}
