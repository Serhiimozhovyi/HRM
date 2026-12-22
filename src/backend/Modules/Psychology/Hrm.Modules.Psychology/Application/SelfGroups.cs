using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Psychology.Domain;
using Hrm.Modules.Psychology.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Psychology.Application;

public sealed record RegisterGroupRequest(int ConsentVersion);

/// <summary>Підприємство для поля «Аудиторія» картки заходу (лише id і назва).</summary>
public sealed record PsychEnterpriseDto(Guid Id, string Name);

/// <summary>
/// Захід для працівника. Опис і посилання на онлайн-зустріч — лише зареєстрованому (<c>MyStatus</c> займає місце); ведучого, мети,
/// учасників і підсумку працівник не бачить. <c>FreeSeats</c> — null, коли місткість не обмежена. PR 4: <c>WaitlistPosition</c> — місце в листі
/// очікування (1 — перший), <c>OfferExpiresAt</c> і <c>CanAcceptOffer</c> — запропоноване місце; <c>CanRegister</c> на повний захід — запис у чергу.
/// </summary>
public sealed record MyGroupDto(
    Guid Id, string Kind, string Title, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string Format, string? Location,
    int? Capacity, int? FreeSeats, DateTimeOffset? RegistrationClosesAt, string Status, string? MyStatus,
    string? Description, string? MeetingLink, bool CanRegister, bool CanCancel,
    int? WaitlistPosition = null, DateTimeOffset? OfferExpiresAt = null, bool CanAcceptOffer = false);

/// <summary>
/// Самозапис працівника на групові заходи (TDD «Психологія, зріз 3», PR 3; ADR-0026). Працівник бачить анонсовані заходи із самозаписом
/// для своєї аудиторії (порожній перелік — усі; інакше підприємство основного місця роботи з Org) і власну участь; чужий захід — 404.
/// Місткість — під <c>SELECT … FOR UPDATE</c> рядка заходу. Журнал доступу — дія клієнта (HMAC <c>psych-user</c>), id заходу без id учасника.
/// Керівник і HR про участь не дізнаються: усе в <c>psych</c>, назовні — сповіщення без змісту заходу.
/// </summary>
public sealed class SelfGroupService(
    PsychDbContext db, ClientService clients, PsychCrypto crypto, PsychSettings settings, PsychAccessLogger log,
    IEmployeeDirectory org, ICurrentUser user, TimeProvider time, GroupWaitlist waitlist, IFeatureToggles toggles)
{
    public const int HistoryDays = 60;
    public const int MaxRows = 200;

    public async Task<IReadOnlyList<MyGroupDto>> My(CancellationToken ct)
    {
        var enterprise = await Enterprise(ct);
        var client = await ClientOfCaller(ct);
        var now = time.GetUtcNow();
        var cancelHours = await settings.GroupsCancelMinHours(ct);
        var queueOn = await WaitlistOn(ct);

        var mine = client is null
            ? new Dictionary<Guid, GroupParticipant>()
            : await db.GroupParticipants.AsNoTracking()
                .Where(p => p.ClientId == client.Id && p.Status != GroupParticipantStatuses.Cancelled)
                .ToDictionaryAsync(p => p.EventId, ct);
        var mineIds = mine.Keys.ToList();
        var since = now.AddDays(-HistoryDays);
        // Власна участь — окремим запитом без ліміту (за 60 днів); анонси — фільтр аудиторії й вільних місць у SQL, потім ліміт:
        // чужі заходи не витісняють свої з вибірки.
        var own = mineIds.Count == 0 ? [] : await db.GroupEvents.AsNoTracking()
            .Where(e => mineIds.Contains(e.Id) && e.StartsAt >= since).ToListAsync(ct);
        var announced = db.GroupEvents.AsNoTracking()
            .Where(e => e.Status == GroupStatuses.Announced && e.SelfRegistration && e.StartsAt > now && !mineIds.Contains(e.Id))
            .Where(e => queueOn || e.Capacity == null || e.Taken < e.Capacity);
        announced = enterprise is { } ent
            ? announced.Where(e => e.AudienceEnterpriseIds.Count == 0 || e.AudienceEnterpriseIds.Contains(ent))
            : announced.Where(e => e.AudienceEnterpriseIds.Count == 0);
        var offers = await announced.OrderBy(e => e.StartsAt).Take(MaxRows).ToListAsync(ct);
        var rows = own.Concat(offers).OrderBy(e => e.StartsAt).ToList();

        var withSecrets = rows.Where(e => mine.TryGetValue(e.Id, out var p) && HasPlace(p)
                                          && (e.Description is not null || e.MeetingLinkProtected is not null)).Select(e => e.Id).ToList();
        // Fail-closed: журнал (id заходів власної участі) зберігається до розшифрування посилань.
        if (withSecrets.Count > 0)
            await log.Write(PsychAccessLogger.ClientKind, AccessActions.List, AccessEntityTypes.GroupEvent, withSecrets, ct);
        var positions = await waitlist.Positions(mine.Values, ct);
        return rows.Select(e => ToDto(e, mine.GetValueOrDefault(e.Id), enterprise, now, cancelHours, queueOn, positions.GetValueOrDefault(e.Id))).ToList();
    }

    public async Task<MyGroupDto> Register(Guid id, RegisterGroupRequest request, CancellationToken ct)
    {
        var userId = user.UserId ?? throw new ForbiddenException();
        var consent = await settings.ConsentVersion(ct);
        var enterprise = await Enterprise(ct);
        var now = time.GetUtcNow();

        // Перевірка до створення клієнта: чужий чи закритий захід не лишає в psych.client нового рядка.
        var preview = await db.GroupEvents.AsNoTracking().FirstOrDefaultAsync(e => e.Id == id, ct);
        if (preview is null || !preview.VisibleToEmployee(enterprise)) throw PsychErrors.NotFound();
        if (request.ConsentVersion != consent)
            throw new AppException("consent_required", "Потрібна згода на обробку даних актуальної версії.");
        EnsureRegistrationOpen(preview, now);

        var client = await clients.EnsureForUser(userId, user.EmployeeId, consent, ct);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var e = await Lock(id, ct) ?? throw PsychErrors.NotFound();
        if (!e.VisibleToEmployee(enterprise)) throw PsychErrors.NotFound();
        EnsureRegistrationOpen(e, now);
        var participant = await db.GroupParticipants.FirstOrDefaultAsync(p => p.EventId == e.Id && p.ClientId == client.Id, ct);
        // Учасник черги може зайняти місце, що звільнилось пізно (без пропозиції, вільне для самозапису).
        if (participant is { TakesSeat: true } || (participant is { Status: GroupParticipantStatuses.Waitlisted } && !e.HasFreeSeat))
            throw new AppException("already_registered", "Ви вже зареєстровані на цей захід.", StatusCodes.Status409Conflict);
        e.EnsureOpen();
        // Місць немає: за увімкненого тогла psych.groups.waitlist — лист очікування (позиція — порядковий номер під блокуванням), інакше 409.
        var queued = !e.HasFreeSeat;
        if (queued && !await WaitlistOn(ct)) throw new AppException("group_full", "Вільних місць немає.", StatusCodes.Status409Conflict);
        if (participant is null)
        {
            participant = new GroupParticipant(e.Id, client.Id, GroupParticipantSources.Self, consent, ConsentSources.SelfService);
            db.GroupParticipants.Add(participant);
        }
        if (queued) participant.JoinWaitlist(e.NextWaitlistSeq(), GroupParticipantSources.Self, consent, ConsentSources.SelfService);
        else
        {
            e.TakeSeat();
            participant.Reactivate(GroupParticipantSources.Self, consent, ConsentSources.SelfService);
            participant.RaiseSelfRegistered();
        }
        client.Touch(now);
        log.Add(PsychAccessLogger.ClientKind, AccessActions.Create, AccessEntityTypes.GroupEvent, [e.Id]);
        try { await db.SaveChangesAsync(ct); }
        catch (Exception ex) when (PsychErrors.IsUnique(ex, PsychDbContext.GroupParticipantIndex))
        {
            throw new AppException("already_registered", "Ви вже зареєстровані на цей захід.", StatusCodes.Status409Conflict);
        }
        await tx.CommitAsync(ct);
        var positions = await waitlist.Positions([participant], ct);
        return ToDto(e, participant, enterprise, now, await settings.GroupsCancelMinHours(ct), queued, positions.GetValueOrDefault(e.Id));
    }

    public async Task Cancel(Guid id, CancellationToken ct)
    {
        var client = await ClientOfCaller(ct) ?? throw PsychErrors.NotFound();
        var now = time.GetUtcNow();
        var cancelHours = await settings.GroupsCancelMinHours(ct);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var e = await Lock(id, ct) ?? throw PsychErrors.NotFound();
        var participant = await db.GroupParticipants.FirstOrDefaultAsync(p => p.EventId == e.Id && p.ClientId == client.Id, ct);
        if (participant is null || participant.Status == GroupParticipantStatuses.Cancelled) throw PsychErrors.NotFound();
        // Працівник скасовує лише власний самозапис; участь, додану психологом, змінює психолог (TDD, уточнення PR 3).
        if (participant.Source != GroupParticipantSources.Self)
            throw new AppException("added_by_staff", "Участь додав психолог служби: щоб скасувати, зверніться до нього.");
        if (!e.IsOpen)
            throw new AppException("group_closed", "Захід проведено або скасовано: змінити участь не можна.", StatusCodes.Status409Conflict);
        switch (participant.Status)
        {
            case GroupParticipantStatuses.Waitlisted:
                // Вихід з листа очікування: місця не займав, строк скасування не діє.
                participant.Cancel();
                break;
            case GroupParticipantStatuses.Offered:
                // Відмова від запропонованого місця: місце — наступному в черзі.
                participant.Cancel();
                e.ReleaseSeat();
                await waitlist.OfferFreeSeats(e, ct);
                break;
            case GroupParticipantStatuses.Registered:
                BookingRules.EnsureCanChange(e.StartsAt, now, cancelHours);
                e.ReleaseSeat();
                participant.Cancel();
                await waitlist.OfferFreeSeats(e, ct);
                break;
            default:
                throw new AppException("participation_not_cancellable", "Цю участь зараз скасувати не можна.", StatusCodes.Status409Conflict);
        }
        log.Add(PsychAccessLogger.ClientKind, AccessActions.Cancel, AccessEntityTypes.GroupEvent, [e.Id]);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>
    /// Прийняти запропоноване місце до <c>offer_expires_at</c> (PR 4). Під блокуванням рядка заходу: прострочення джобою й прийняття не
    /// розминаються. 409 <c>no_offer</c> — місце не пропонувалось; 409 <c>offer_expired</c> — строк минув (місце піде наступному).
    /// </summary>
    public async Task<MyGroupDto> AcceptOffer(Guid id, CancellationToken ct)
    {
        var client = await ClientOfCaller(ct) ?? throw PsychErrors.NotFound();
        var enterprise = await Enterprise(ct);
        var now = time.GetUtcNow();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var e = await Lock(id, ct) ?? throw PsychErrors.NotFound();
        var participant = await db.GroupParticipants.FirstOrDefaultAsync(p => p.EventId == e.Id && p.ClientId == client.Id, ct);
        if (participant is null || participant.Status == GroupParticipantStatuses.Cancelled) throw PsychErrors.NotFound();
        if (!e.IsOpen)
            throw new AppException("group_closed", "Захід проведено або скасовано: змінити участь не можна.", StatusCodes.Status409Conflict);
        if (participant.Status != GroupParticipantStatuses.Offered)
            throw new AppException("no_offer", "Місце вам не пропонувалось.", StatusCodes.Status409Conflict);
        if (!participant.OfferActive(now) || now >= e.StartsAt - TimeSpan.FromHours(await settings.GroupsCancelMinHours(ct)))
            throw new AppException("offer_expired", "Строк підтвердження минув.", StatusCodes.Status409Conflict);
        participant.AcceptOffer();
        client.Touch(now);
        log.Add(PsychAccessLogger.ClientKind, AccessActions.Update, AccessEntityTypes.GroupEvent, [e.Id]);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return ToDto(e, participant, enterprise, now, await settings.GroupsCancelMinHours(ct), await WaitlistOn(ct), null);
    }

    /// <summary>Файл календаря заходу з підтвердженим місцем: та сама нейтральна подія, що й для консультації, без виду й назви заходу.</summary>
    public async Task<string> Calendar(Guid id, CancellationToken ct)
    {
        var client = await ClientOfCaller(ct) ?? throw PsychErrors.NotFound();
        var participant = await db.GroupParticipants.AsNoTracking().FirstOrDefaultAsync(p => p.EventId == id && p.ClientId == client.Id, ct);
        if (participant is null || !HasPlace(participant)) throw PsychErrors.NotFound();
        var e = await db.GroupEvents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw PsychErrors.NotFound();
        if (!e.IsOpen) throw new AppException("group_closed", "Захід проведено або скасовано.", StatusCodes.Status409Conflict);
        await log.Write(PsychAccessLogger.ClientKind, AccessActions.Export, AccessEntityTypes.GroupEvent, [e.Id], ct);
        return CareCalendar.Build(crypto, participant.Id, e.StartsAt, e.EndsAt, time.GetUtcNow());
    }

    /// <summary>Опис і посилання — учасникові з підтвердженим місцем (не пропозиція й не черга).</summary>
    private static bool HasPlace(GroupParticipant p) => p.TakesSeat && p.Status != GroupParticipantStatuses.Offered;

    private async Task<bool> WaitlistOn(CancellationToken ct) => await toggles.IsEnabled(PsychologyModule.GroupsWaitlist.Key, ct);

    private static void EnsureRegistrationOpen(GroupEvent e, DateTimeOffset now)
    {
        if (!e.RegistrationOpen(now))
            throw new AppException("registration_closed", "Реєстрацію на цей захід закрито.");
    }

    /// <summary>Підприємство основного місця роботи з Org; без зв'язку з особою чи призначення — null (видно лише заходи для всіх).</summary>
    private async Task<Guid?> Enterprise(CancellationToken ct) =>
        user.EmployeeId is { } person ? (await org.GetCard(person, ct))?.EnterpriseId : null;

    private async Task<Client?> ClientOfCaller(CancellationToken ct) =>
        user.UserId is { } id ? await clients.FindByUser(id, ct) : null;

    private Task<GroupEvent?> Lock(Guid id, CancellationToken ct) =>
        db.GroupEvents.FromSql($"select g.*, g.xmin from psych.group_event g where id = {id} for update").FirstOrDefaultAsync(ct);

    private MyGroupDto ToDto(GroupEvent e, GroupParticipant? p, Guid? enterprise, DateTimeOffset now, int cancelHours, bool queueOn, int? position)
    {
        var registered = p is not null && HasPlace(p);
        var link = registered && e.Format == Formats.Online
            ? crypto.UnprotectOrNull("group_event", e.Id, "meeting_link", e.MeetingLinkProtected) : null;
        var canRegister = e.VisibleToEmployee(enterprise) && e.RegistrationOpen(now)
                          && (((p is null || p.Status == GroupParticipantStatuses.Cancelled) && (e.HasFreeSeat || queueOn))
                              || (p is { Status: GroupParticipantStatuses.Waitlisted } && e.HasFreeSeat));
        var offerActive = p is not null && p.OfferActive(now) && e.IsOpen;
        var canCancel = e.IsOpen && (p is { Status: GroupParticipantStatuses.Waitlisted } || offerActive
                        || (p is { Status: GroupParticipantStatuses.Registered, Source: GroupParticipantSources.Self } && e.StartsAt - now >= TimeSpan.FromHours(cancelHours)));
        return new MyGroupDto(e.Id, e.Kind, e.Title, e.StartsAt, e.EndsAt, e.Format, e.Location, e.Capacity, e.FreeSeats,
            e.RegistrationClosesAt, e.Status, p?.Status, registered ? e.Description : null, link, canRegister, canCancel,
            p?.Status == GroupParticipantStatuses.Waitlisted ? position : null,
            p?.Status == GroupParticipantStatuses.Offered ? p.OfferExpiresAt : null, offerActive);
    }
}
