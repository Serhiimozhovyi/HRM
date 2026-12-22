using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Platform.Messaging;
using Hrm.Platform.Domain;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Development.Application;

/// <summary>
/// Зріз 3 (ТЗ 8), PR 4: заходи, за які відповідає поточний користувач. Дозволу навчання не треба — право дає ознака «відповідальний» у заході; чужий захід — 404.
/// Відповідальний бачить усіх учасників свого заходу поіменно (щоб попередити людей без облікового запису, Q-296, і відмітити присутніх); перегляд — у журналі доступу.
/// </summary>
internal sealed class MyTrainingEvents(DevelopmentDbContext db, LearningPeople people, TrainingEvents events, ICurrentUser user, IAccessLog accessLog, IMessengerReach messenger, TimeProvider time)
{
    private const int PastDays = 60;
    private const int MaxItems = 100;

    public async Task<IReadOnlyList<LearningEventDto>> List(CancellationToken ct)
    {
        var since = time.GetUtcNow().AddDays(-PastDays);
        var rows = await Mine().Where(e => e.EndsAt >= since || e.Status == TrainingEventStatuses.Planned || e.Status == TrainingEventStatuses.InProgress)
            .OrderBy(e => e.StartsAt).ThenBy(e => e.Id).Take(MaxItems).Select(e => new { Event = e, Version = EF.Property<uint>(e, "xmin") }).ToListAsync(ct);
        return await events.Dtos(rows.Select(r => (r.Event, r.Version)).ToList(), ct);
    }

    public async Task<LearningMyEventDto> Get(Guid id, CancellationToken ct)
    {
        var row = await Mine().Where(e => e.Id == id).Select(e => new { Event = e, Version = EF.Property<uint>(e, "xmin") }).FirstOrDefaultAsync(ct)
                  ?? throw new NotFoundException("event_not_found", "Захід не знайдено.");
        var participants = await db.TrainingParticipants.AsNoTracking().Where(p => p.EventId == id).ToListAsync(ct);
        var ids = participants.Select(p => p.PersonId).ToList();
        var cards = await people.Cards(ids, ct);
        var (users, dismissed) = await people.Reach(ids, ct);
        var linked = await messenger.LinkedPersons(ids, ct);
        var items = participants.Select(p =>
            {
                cards.TryGetValue(p.PersonId, out var card);
                return new LearningMyEventPersonDto(p.PersonId, card?.FullName ?? "—", card?.DepartmentName, card?.PositionName, users.ContainsKey(p.PersonId), !dismissed.Contains(p.PersonId), linked.Contains(p.PersonId));
            })
            .OrderBy(p => p.FullName, StringComparer.CurrentCulture).ThenBy(p => p.PersonId).ToList();
        if (items.Count > 0)
            await accessLog.RecordMany("training_participant", ids, AccessActions.View, $"event={id};count={items.Count};responsible", ct);
        return new LearningMyEventDto((await events.Dtos([(row.Event, row.Version)], ct))[0], items, items.Count(i => i.Working && !i.HasAccount && (!i.HasTelegram || row.Event.Status == TrainingEventStatuses.Cancelled)));
    }

    /// <summary>Заходи користувача: за обліковим записом у заході або за особою, з якою він зв'язаний (запис могли створити після заходу).</summary>
    private IQueryable<TrainingEvent> Mine()
    {
        var me = user.UserId ?? throw new ForbiddenException();
        var person = user.EmployeeId;
        return db.TrainingEvents.AsNoTracking().Where(e => e.ResponsibleUserId == me || (person != null && e.ResponsiblePersonId == person));
    }
}

/// <summary><c>HasAccount</c> false — повідомлень від HRM людина не отримує: її попереджає відповідальний; <c>Working</c> false — вже не працює, попереджати не треба;
/// <c>HasTelegram</c> — без облікового запису, але нагадування за день і за годину прийдуть у Telegram (про перенесення й скасування каже відповідальний).</summary>
public sealed record LearningMyEventPersonDto(Guid PersonId, string FullName, string? DepartmentName, string? PositionName, bool HasAccount, bool Working, bool HasTelegram);

public sealed record LearningMyEventDto(LearningEventDto Event, IReadOnlyList<LearningMyEventPersonDto> Participants, int WithoutAccount);
